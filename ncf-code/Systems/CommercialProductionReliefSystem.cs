// <copyright file="CommercialProductionReliefSystem.cs" company="River-Mochi">
// Copyright (c) 2026 River-Mochi. All rights reserved.
// Licensed under the GNU General Public License v3.0 or later,
// with the Cities: Skylines II Linking Exception.
// See LICENSE and LICENSE-EXCEPTION in the project root.
// This notice MUST be kept with copies or substantial portions of this code.
// ================= </copyright> ======================

// File: Systems/CommercialProductionReliefSystem.cs
// Purpose: Prevent excessive commercial service production before NEC develops.

using Colossal.Serialization.Entities;

using CS2Shared.RiverMochi;

using Game;
using Game.Economy;
using Game.Prefabs;
using Game.Simulation;

using Unity.Burst;
using Unity.Burst.Intrinsics;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;

namespace NoCustomersFix.Systems
{
    internal struct CommercialProductionEmployeeRestore
    {
        public Entity m_Company;
        public int m_Index;
        public Game.Companies.Employee m_Employee;

        // Is this slot still the one prepare nulled?
        // - masked slots keep their level, only m_Worker is cleared
        // - a real worker there means the buffer moved on (RemoveAtSwapBack)
        // - a different level means a different employee landed in the slot
        // Index alone is not enough: restoring over a real employee would
        // duplicate one citizen and lose another.
        public readonly bool MatchesMaskedSlot(
            in Game.Companies.Employee slot)
        {
            return slot.m_Worker == Entity.Null &&
                slot.m_Level == m_Employee.m_Level;
        }
    }

    /// <summary>
    /// Temporarily reduces workforce seen by vanilla production calculation.
    /// </summary>
    public partial class CommercialProductionReliefPrepareSystem : GameSystemBase
    {
        private const float kPreventiveRatio = 0.80f;
        private const float kStrongRatio = 0.84f;

        private EntityQuery m_CompanyQuery;
        private SimulationSystem m_SimulationSystem = null!;

        private NativeQueue<CommercialProductionEmployeeRestore> m_RestoreEntries;
#if DEBUG || NCF_PERF_TEST
        // Per-pass Burst counters: preventive companies, strong companies,
        // masked employees, restored employees, skipped restorations.
        private NativeArray<int> m_Counts;
#endif

        private JobHandle m_AdjustJob;
        private JobHandle m_RestoreJob;

        // Release-visible, but capped: a stranded mask should never happen.
        private int m_StrandedRestoreLogs;

#if DEBUG
        private int m_UpdateCount;
        private int m_WindowPreventiveCompanies;
        private int m_WindowStrongCompanies;
#endif

#if DEBUG || NCF_PERF_TEST
        private int m_PerfProductionUpdates;
        private long m_PerfProductionWaitTicks;
        private long m_PerfProductionPrepareTicks;
        private long m_PerfPreventiveCompanies;
        private long m_PerfStrongCompanies;
        private long m_PerfMaskedEmployees;
        private long m_PerfRestoredEmployees;
        private long m_PerfSkippedRestorations;
        private long m_PerfSlotChanged;
        private long m_PerfStrandedDrained;
        private long m_PerfProductionCandidates;
        private long m_PerfProductionStockChecks;
        private long m_PerfProductionStockRejected;
#endif

        internal NativeQueue<CommercialProductionEmployeeRestore> RestoreEntries => m_RestoreEntries;

        internal JobHandle AdjustJob => m_AdjustJob;
#if DEBUG || NCF_PERF_TEST
        internal NativeArray<int> PerfCounters => m_Counts;
#endif

        public override int GetUpdateInterval(SystemUpdatePhase phase)
        {
            return 262144 / (EconomyUtils.kCompanyUpdatesPerDay * 16);
        }

        protected override void OnCreate()
        {
            base.OnCreate();

            m_SimulationSystem = World.GetOrCreateSystemManaged<SimulationSystem>();

            m_CompanyQuery =
                GetEntityQuery(
                    new EntityQueryDesc
                    {
                        All =
                            new ComponentType[]
                            {
                                ComponentType.ReadOnly<Game.Companies.CommercialCompany>(),
                                ComponentType.ReadOnly<Game.Companies.ServiceAvailable>(),
                                ComponentType.ReadOnly<PrefabRef>(),
                                ComponentType.ReadOnly<Game.Economy.Resources>(),
                                ComponentType.ReadWrite<Game.Companies.Employee>(),
                                ComponentType.ReadOnly<UpdateFrame>(),
                            },

                        None =
                            new ComponentType[]
                            {
                                ComponentType.ReadOnly<Game.Common.Deleted>(),
                                ComponentType.ReadOnly<Game.Tools.Temp>(),
                            },
                    });

            m_RestoreEntries =
                new NativeQueue<CommercialProductionEmployeeRestore>(
                    Allocator.Persistent);

#if DEBUG || NCF_PERF_TEST
            // 0 = preventive companies; 1 = strong companies;
            // 2 = masked employees; 3 = restored; 4 = skipped restores;
            // 5-7 = candidates/stock checks/stock rejected;
            // 8 = slot no longer ours; 9 = masks drained outside the job.
            m_Counts = new NativeArray<int>(10, Allocator.Persistent);
#endif

            RequireForUpdate(m_CompanyQuery);
        }

        protected override void OnDestroy()
        {
            m_RestoreJob.Complete();
            m_AdjustJob.Complete();

            // Unmask before the records are gone. A mod reload or a system
            // teardown inside a live city would otherwise leave employees
            // with no worker, and WorkProviderSystem lays those off.
            DrainPendingRestores("destroy");

            if (m_RestoreEntries.IsCreated)
            {
                m_RestoreEntries.Dispose();
            }

#if DEBUG || NCF_PERF_TEST
            if (m_Counts.IsCreated)
            {
                m_Counts.Dispose();
            }
#endif

            base.OnDestroy();
        }

        protected override void OnGameLoaded(Context serializationContext)
        {
            base.OnGameLoaded(serializationContext);

            m_RestoreJob.Complete();
            m_AdjustJob.Complete();

            // Do not replay here: these entity ids belong to the world that
            // was just replaced and can now point at anything.
            if (m_RestoreEntries.IsCreated && m_RestoreEntries.Count > 0)
            {
                LogUtils.Info(
                    "[NCF-PRODUCTION] dropped " +
                    $"{m_RestoreEntries.Count} masked employee records on load");
            }

            m_RestoreEntries.Clear();
#if DEBUG || NCF_PERF_TEST
            for (int index = 0; index < m_Counts.Length; index++)
            {
                m_Counts[index] = 0;
            }
#endif

#if DEBUG
            m_UpdateCount = 0;
            m_WindowPreventiveCompanies = 0;
            m_WindowStrongCompanies = 0;
#endif
#if DEBUG || NCF_PERF_TEST
            m_PerfProductionUpdates = 0;
            m_PerfProductionWaitTicks = 0;
            m_PerfProductionPrepareTicks = 0;
            m_PerfPreventiveCompanies = 0;
            m_PerfStrongCompanies = 0;
            m_PerfMaskedEmployees = 0;
            m_PerfRestoredEmployees = 0;
            m_PerfSkippedRestorations = 0;
            m_PerfSlotChanged = 0;
            m_PerfStrandedDrained = 0;
            m_PerfProductionCandidates = 0;
            m_PerfProductionStockChecks = 0;
            m_PerfProductionStockRejected = 0;
#endif
            m_StrandedRestoreLogs = 0;
        }

        protected override void OnUpdate()
        {
#if NCF_PERF_TEST
            if (!Mod.ProductionReliefEnabled)
            {
                return;
            }
#endif
#if DEBUG || NCF_PERF_TEST
            long perfStarted = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
            // The previous ServiceCompany pass must be completely restored
            // before the shared queue is reused. Complete the writer too:
            // if the restore system skipped a pass, m_RestoreJob is stale and
            // the prepare job may still be filling the queue.
            m_RestoreJob.Complete();
            m_AdjustJob.Complete();
#if DEBUG || NCF_PERF_TEST
            long perfWaitFinished = System.Diagnostics.Stopwatch.GetTimestamp();

            // Jobs are complete: previous pass counters are safe to read.
            m_PerfPreventiveCompanies += m_Counts[0];
            m_PerfStrongCompanies += m_Counts[1];
            m_PerfMaskedEmployees += m_Counts[2];
            m_PerfRestoredEmployees += m_Counts[3];
            m_PerfSkippedRestorations += m_Counts[4];
            m_PerfProductionCandidates += m_Counts[5];
            m_PerfProductionStockChecks += m_Counts[6];
            m_PerfProductionStockRejected += m_Counts[7];
            m_PerfSlotChanged += m_Counts[8];
            m_PerfStrandedDrained += m_Counts[9];
#endif

#if DEBUG
            m_WindowPreventiveCompanies += m_Counts[0];
            m_WindowStrongCompanies += m_Counts[1];

            m_UpdateCount++;

            if (m_UpdateCount % 256 == 0)
            {
                LogUtils.Info(
                    "[NCF-PRODUCTION] " +
                    $"updates=256 preventive={m_WindowPreventiveCompanies} " +
                    $"strong={m_WindowStrongCompanies} " +
                    "curve=mixed 65-84:commercial share, retail 80-84:~50%, hotel 80-84:~40%, >=84:0% production workforce; jobs unchanged");

                m_WindowPreventiveCompanies = 0;
                m_WindowStrongCompanies = 0;
            }
#endif

#if DEBUG || NCF_PERF_TEST
            for (int index = 0; index < m_Counts.Length; index++)
            {
                m_Counts[index] = 0;
            }
#endif
            // Anything still queued was never restored - the restore system
            // was skipped, disabled or threw. Clearing it here would strand
            // those employees with no worker. Put them back first.
            // After the counter reset, so the count survives to be logged.
            DrainPendingRestores("prepare");

            uint updateFrame =
                SimulationUtils.GetUpdateFrameWithInterval(
                    m_SimulationSystem.frameIndex,
                    (uint)GetUpdateInterval(SystemUpdatePhase.GameSimulation),
                    16);

            m_CompanyQuery.SetSharedComponentFilter(new UpdateFrame(updateFrame));

            ApplyProductionReliefJob job =
                new()
                {
                    m_EntityType = SystemAPI.GetEntityTypeHandle(),

                    m_ServiceAvailableType =
                        SystemAPI.GetComponentTypeHandle<Game.Companies.ServiceAvailable>(true),

                    m_PrefabRefType =
                        SystemAPI.GetComponentTypeHandle<PrefabRef>(true),

                    m_ResourcesType =
                        SystemAPI.GetBufferTypeHandle<Game.Economy.Resources>(true),

                    m_EmployeeType =
                        SystemAPI.GetBufferTypeHandle<Game.Companies.Employee>(),

                    m_ServiceCompanyDatas =
                        SystemAPI.GetComponentLookup<Game.Companies.ServiceCompanyData>(true),

                    m_ProcessDatas =
                        SystemAPI.GetComponentLookup<IndustrialProcessData>(true),
                    m_PropertyRenters = SystemAPI.GetComponentLookup<Game.Buildings.PropertyRenter>(true),
                    m_AllPrefabs = SystemAPI.GetComponentLookup<PrefabRef>(true),
                    m_PropertyData = SystemAPI.GetComponentLookup<BuildingPropertyData>(true),
                    m_MixedShare = SystemAPI.TryGetSingleton<EconomyParameterData>(out var economy)
                        ? economy.m_MixedBuildingCompanyRentPercentage : 1f,

                    m_RestoreEntries = m_RestoreEntries,
#if DEBUG || NCF_PERF_TEST
                    m_Counts = m_Counts,
#endif
                };

            // The company bucket scan can be large; keep it inside Burst.
            m_AdjustJob = job.ScheduleByRef(m_CompanyQuery, Dependency);
            Dependency = m_AdjustJob;

#if DEBUG || NCF_PERF_TEST
            long perfFinished = System.Diagnostics.Stopwatch.GetTimestamp();
            m_PerfProductionUpdates++;
            m_PerfProductionWaitTicks += perfWaitFinished - perfStarted;
            m_PerfProductionPrepareTicks += perfFinished - perfWaitFinished;

            if (m_PerfProductionUpdates >= 256)
            {
                double ms = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                LogUtils.Info(
                    "[NCF-PERF-PRODUCTION] " +
                    $"updates={m_PerfProductionUpdates} " +
                    $"restoreWaitMs={(m_PerfProductionWaitTicks * ms):F1} " +
                    $"prepareScheduleMs={(m_PerfProductionPrepareTicks * ms):F1} " +
                    $"preventiveAt={kPreventiveRatio:F2} strongAt={kStrongRatio:F2} " +
                    "mixedPreventiveAt=0.65 mixedProduction=commercialShare hiringTargetsChanged=false " +
                    $"preventiveCompanies={m_PerfPreventiveCompanies} " +
                    $"strongCompanies={m_PerfStrongCompanies} " +
                    $"maskedEmployees={m_PerfMaskedEmployees} " +
                    $"restoredEmployees={m_PerfRestoredEmployees} " +
                    $"skippedRestorations={m_PerfSkippedRestorations} " +
                    $"slotChanged={m_PerfSlotChanged} " +
                    $"strandedDrained={m_PerfStrandedDrained} " +
                    $"candidateCompanies={m_PerfProductionCandidates} " +
                    $"stockChecks={m_PerfProductionStockChecks} " +
                    $"stockRejected={m_PerfProductionStockRejected}");
                m_PerfProductionUpdates = 0;
                m_PerfProductionWaitTicks = 0;
                m_PerfProductionPrepareTicks = 0;
                m_PerfPreventiveCompanies = 0;
                m_PerfStrongCompanies = 0;
                m_PerfMaskedEmployees = 0;
                m_PerfRestoredEmployees = 0;
                m_PerfSkippedRestorations = 0;
                m_PerfSlotChanged = 0;
                m_PerfStrandedDrained = 0;
                m_PerfProductionCandidates = 0;
                m_PerfProductionStockChecks = 0;
                m_PerfProductionStockRejected = 0;
            }
#endif
        }

        // Last-resort unmask, outside the job. Only runs when records are
        // still queued after the restore pass should have emptied them.
        // Same slot check as the job: never write over a real employee.
        // No CompleteDependency needed: EntityManager.GetBuffer completes
        // read+write deps on the type itself, unlike chunk handle reads.
        private void DrainPendingRestores(string reason)
        {
            if (!m_RestoreEntries.IsCreated ||
                m_RestoreEntries.Count == 0)
            {
                return;
            }

            if (World == null ||
                !World.IsCreated)
            {
                m_RestoreEntries.Clear();
                return;
            }

            int pending = m_RestoreEntries.Count;
            int restored = 0;

            while (m_RestoreEntries.TryDequeue(
                       out CommercialProductionEmployeeRestore restore))
            {
                if (!EntityManager.Exists(restore.m_Company) ||
                    !EntityManager.HasBuffer<Game.Companies.Employee>(
                        restore.m_Company))
                {
                    continue;
                }

                DynamicBuffer<Game.Companies.Employee> employees =
                    EntityManager.GetBuffer<Game.Companies.Employee>(
                        restore.m_Company);

                if (restore.m_Index < 0 ||
                    restore.m_Index >= employees.Length ||
                    !restore.MatchesMaskedSlot(employees[restore.m_Index]))
                {
                    continue;
                }

                employees[restore.m_Index] = restore.m_Employee;
                restored++;
            }

#if DEBUG || NCF_PERF_TEST
            if (m_Counts.IsCreated)
            {
                m_Counts[9] += restored;
            }
#endif

            // Worth seeing in a retail log, but never as a stream.
            if (m_StrandedRestoreLogs < 3)
            {
                m_StrandedRestoreLogs++;
                LogUtils.Info(
                    "[NCF-PRODUCTION] " +
                    $"unmasked {restored}/{pending} employees outside the " +
                    $"restore pass ({reason}); jobs kept");
            }
        }

        internal void SetRestoreJob(JobHandle restoreJob)
        {
            m_RestoreJob = restoreJob;
        }

#if NCF_PERF_TEST
        internal bool HasPendingRestoreWork()
        {
            // A toggle can turn OFF after the prepare job but before restore.
            // Complete outstanding jobs before inspecting their shared queue.
            m_AdjustJob.Complete();
            m_RestoreJob.Complete();
            return m_RestoreEntries.IsCreated && m_RestoreEntries.Count > 0;
        }
#endif

        [BurstCompile]
        private struct ApplyProductionReliefJob : IJobChunk
        {
            [ReadOnly]
            public EntityTypeHandle m_EntityType;

            [ReadOnly]
            public ComponentTypeHandle<Game.Companies.ServiceAvailable> m_ServiceAvailableType;

            [ReadOnly]
            public ComponentTypeHandle<PrefabRef> m_PrefabRefType;

            [ReadOnly]
            public BufferTypeHandle<Game.Economy.Resources> m_ResourcesType;

            public BufferTypeHandle<Game.Companies.Employee> m_EmployeeType;

            [ReadOnly]
            public ComponentLookup<Game.Companies.ServiceCompanyData> m_ServiceCompanyDatas;

            [ReadOnly]
            public ComponentLookup<IndustrialProcessData> m_ProcessDatas;
            [ReadOnly] public ComponentLookup<Game.Buildings.PropertyRenter> m_PropertyRenters;
            [ReadOnly] public ComponentLookup<PrefabRef> m_AllPrefabs;
            [ReadOnly] public ComponentLookup<BuildingPropertyData> m_PropertyData;
            public float m_MixedShare;

            public NativeQueue<CommercialProductionEmployeeRestore> m_RestoreEntries;

#if DEBUG || NCF_PERF_TEST
            public NativeArray<int> m_Counts;
#endif

            public void Execute(
                in ArchetypeChunk chunk,
                int unfilteredChunkIndex,
                bool useEnabledMask,
                in v128 chunkEnabledMask)
            {
                NativeArray<Entity> entities =
                    chunk.GetNativeArray(m_EntityType);

                NativeArray<Game.Companies.ServiceAvailable> services =
                    chunk.GetNativeArray(ref m_ServiceAvailableType);

                NativeArray<PrefabRef> prefabs =
                    chunk.GetNativeArray(ref m_PrefabRefType);

                BufferAccessor<Game.Economy.Resources> resources =
                    chunk.GetBufferAccessor(ref m_ResourcesType);

                BufferAccessor<Game.Companies.Employee> employees =
                    chunk.GetBufferAccessor(ref m_EmployeeType);

                ChunkEntityEnumerator enumerator =
                    new(
                        useEnabledMask,
                        chunkEnabledMask,
                        chunk.Count);

                while (enumerator.NextEntityIndex(out int i))
                {
                    Entity prefab = prefabs[i].m_Prefab;

                    if (!m_ServiceCompanyDatas.HasComponent(prefab) ||
                        !m_ProcessDatas.HasComponent(prefab))
                    {
                        continue;
                    }

                    Resource resource =
                        m_ProcessDatas[prefab].m_Output.m_Resource;

                    // Hotels also receive production relief.
                    // HotelBalanceSystem separately handles room occupancy.
                    if (resource == Resource.NoResource ||
                        EconomyUtils.IsOfficeResource(resource))
                    {
                        continue;
                    }


                    Game.Companies.ServiceCompanyData serviceData =
                        m_ServiceCompanyDatas[prefab];

                    if (serviceData.m_MaxService <= 0)
                    {
                        continue;
                    }

#if DEBUG || NCF_PERF_TEST
                    m_Counts[5]++;
#endif
                    int available =
                        math.clamp(
                            services[i].m_ServiceAvailable,
                            0,
                            serviceData.m_MaxService);

                    float unusedRatio =
                        (float)available /
                        serviceData.m_MaxService;

                    if (unusedRatio < 0.65f) continue;
                    bool mixed = math.isfinite(m_MixedShare) && m_MixedShare > 0f && m_MixedShare < 1f &&
                        resource != Resource.Lodging &&
                        m_PropertyRenters.TryGetComponent(entities[i], out var renter) &&
                        m_AllPrefabs.TryGetComponent(renter.m_Property, out var propertyPrefab) &&
                        m_PropertyData.TryGetComponent(propertyPrefab.m_Prefab, out var property) &&
                        Game.Buildings.PropertyUtils.IsMixedBuilding(property);
                    // Mixed-use production relief begins earlier, but is still
                    // conditional on excess service and stock. Keep real jobs.
                    if (unusedRatio < (mixed ? 0.65f : kPreventiveRatio))
                    {
                        continue;
                    }

#if DEBUG || NCF_PERF_TEST
                    m_Counts[6]++;
#endif
                    // Check stock only for shops with high unused Service.
                    if (EconomyUtils.GetResources(resource, resources[i]) <= 200)
                    {
#if DEBUG || NCF_PERF_TEST
                        m_Counts[7]++;
#endif
                        continue;
                    }

                    bool isHotel = resource == Resource.Lodging;
                    bool strong = unusedRatio >= kStrongRatio;

                    DynamicBuffer<Game.Companies.Employee> companyEmployees =
                        employees[i];

                    if (companyEmployees.Length == 0)
                    {
                        continue;
                    }

                    bool changed = false;
                    int mixedWorkersToKeep = mixed
                        ? math.max(1, (int)math.ceil(companyEmployees.Length * m_MixedShare)) : 0;

                    for (int j = 0; j < companyEmployees.Length; j++)
                    {
                        // Preventive: ~40% hotel workforce, ~50% retail.
                        // Strong: temporarily stop all Service production.
                        if (!strong)
                        {
                            bool keepWorker = mixed ? j < mixedWorkersToKeep : isHotel
                                ? (j % 10) < 4
                                : (j & 1) == 0;

                            if (keepWorker)
                            {
                                continue;
                            }
                        }

                        Game.Companies.Employee employee =
                            companyEmployees[j];

                        if (employee.m_Worker == Entity.Null)
                        {
                            continue;
                        }

                        m_RestoreEntries.Enqueue(
                            new CommercialProductionEmployeeRestore
                            {
                                m_Company = entities[i],
                                m_Index = j,
                                m_Employee = employee,
                            });

                        // GetWorkforce ignores an Employee whose worker is not
                        // a valid Citizen. The real entry is restored immediately
                        // after ServiceCompanySystem finishes.
                        //
                        // A save cannot catch the null: SaveGameSystem runs
                        // in MainLoop, GameSimulation in LateUpdate, and
                        // phases never nest, so prepare and restore always
                        // share one pass.
                        employee.m_Worker = Entity.Null;
                        companyEmployees[j] = employee;
#if DEBUG || NCF_PERF_TEST
                        m_Counts[2]++;
#endif
                        changed = true;
                    }

                    if (!changed)
                    {
                        continue;
                    }

#if DEBUG || NCF_PERF_TEST
                    if (strong)
                    {
                        m_Counts[1]++;
                    }
                    else
                    {
                        m_Counts[0]++;
                    }
#endif
                }
            }
        }
    }

    public partial class CommercialProductionReliefRestoreSystem : GameSystemBase
    {
        private CommercialProductionReliefPrepareSystem m_PrepareSystem = null!;

        public override int GetUpdateInterval(SystemUpdatePhase phase)
        {
            return 262144 / (EconomyUtils.kCompanyUpdatesPerDay * 16);
        }

        protected override void OnCreate()
        {
            base.OnCreate();

            m_PrepareSystem =
                World.GetOrCreateSystemManaged<CommercialProductionReliefPrepareSystem>();
        }

        protected override void OnUpdate()
        {
#if NCF_PERF_TEST
            // Never strand temporarily masked employees when OFF is selected.
            // If nothing is pending, OFF remains passive.
            if (!Mod.ProductionReliefEnabled && !m_PrepareSystem.HasPendingRestoreWork())
            {
                return;
            }
#endif
            RestoreProductionReliefJob job =
                new()
                {
                    m_Employees =
                        SystemAPI.GetBufferLookup<Game.Companies.Employee>(),

                    m_RestoreEntries =
                        m_PrepareSystem.RestoreEntries,
#if DEBUG || NCF_PERF_TEST
                    m_Counts = m_PrepareSystem.PerfCounters,
#endif
                };

            // Dependency also includes vanilla's Employee-buffer reader, so
            // restoration happens only after ServiceCompanySystem is finished.
            JobHandle dependencies =
                JobHandle.CombineDependencies(
                    Dependency,
                    m_PrepareSystem.AdjustJob);

            JobHandle restoreJob =
                job.Schedule(dependencies);

            Dependency = restoreJob;

            m_PrepareSystem.SetRestoreJob(restoreJob);
        }

        [BurstCompile]
        private struct RestoreProductionReliefJob : IJob
        {
            public BufferLookup<Game.Companies.Employee> m_Employees;

            public NativeQueue<CommercialProductionEmployeeRestore> m_RestoreEntries;
#if DEBUG || NCF_PERF_TEST
            public NativeArray<int> m_Counts;
#endif

            public void Execute()
            {
                while (m_RestoreEntries.TryDequeue(
                           out CommercialProductionEmployeeRestore restore))
                {
                    if (!m_Employees.HasBuffer(restore.m_Company))
                    {
#if DEBUG || NCF_PERF_TEST
                        m_Counts[4]++;
#endif
                        continue;
                    }

                    DynamicBuffer<Game.Companies.Employee> employees =
                        m_Employees[restore.m_Company];

                    if (restore.m_Index < 0 ||
                        restore.m_Index >= employees.Length)
                    {
#if DEBUG || NCF_PERF_TEST
                        m_Counts[4]++;
#endif
                        continue;
                    }

                    // Bounds are not identity. If the slot no longer carries
                    // our mask, someone reshuffled the buffer and the real
                    // employee living there now keeps their job.
                    if (!restore.MatchesMaskedSlot(employees[restore.m_Index]))
                    {
#if DEBUG || NCF_PERF_TEST
                        m_Counts[8]++;
#endif
                        continue;
                    }

                    employees[restore.m_Index] = restore.m_Employee;
#if DEBUG || NCF_PERF_TEST
                    m_Counts[3]++;
#endif
                }
            }
        }
    }
}
