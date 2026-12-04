// <copyright file="CommercialBalancePrepareSystem.cs" company="River-Mochi">
// Copyright (c) 2026 River-Mochi. All rights reserved.
// Licensed under the GNU General Public License v3.0 or later,
// with the Cities: Skylines II Linking Exception.
// See LICENSE and LICENSE-EXCEPTION in the project root.
// This notice MUST be kept with copies or substantial portions of this code.
// ================= </copyright> ======================

// File: Systems/CommercialBalancePrepareSystem.cs
// Purpose: Burst snapshot of households eligible for post-vanilla NEC correction runs as IJobChunk

using Colossal.Serialization.Entities;

using Game;
using Game.Simulation;

using Unity.Burst;
using Unity.Burst.Intrinsics;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;

namespace NoCustomersFix.Systems
{
    /// <summary>
    /// Captures household candidates before vanilla shopping runs.
    /// </summary>
    public partial class CommercialBalancePrepareSystem : GameSystemBase
    {
        // Start with a small snapshot; expand only when needed.
        private const int kInitialSnapshotCandidates = 4096;
        private const int kLowWarningSnapshotCandidates = 1024;
        private const int kMaximumSnapshotCandidates = 32768;

        private int m_CandidateLimit = kInitialSnapshotCandidates;
        private int m_LastCapturedLimit = kInitialSnapshotCandidates;
        private bool m_WasLowWarningMode;
        private int m_ZeroYieldStreak;
        private int m_ZeroYieldSkipsRemaining;
        private int m_ZeroYieldProbeCount;
        private EntityQuery m_HouseholdQuery;
        private NativeList<Entity> m_ReadyHouseholds;

        private SimulationSystem m_SimulationSystem = null!;
        private CommercialBalanceSystem m_BalanceSystem = null!;

        private JobHandle m_SnapshotJob;
        private uint m_CapturedSimulationFrame = uint.MaxValue;

#if DEBUG || NCF_PERF_TEST
        private int m_PerfPrepareUpdates;
        private int m_PerfPrepareScheduled;
        private int m_PerfCappedSnapshots;
        private int m_PerfExpandedLimits;
        private int m_PerfZeroYieldSkips;
        private long m_PerfPreviousWaitTicks;
        private long m_PerfSetupScheduleTicks;

        private void RecordPreparePerf(long started, long afterPrevious, bool scheduled)
        {
            long finished = System.Diagnostics.Stopwatch.GetTimestamp();
            m_PerfPrepareUpdates++;
            if (scheduled)
            {
                m_PerfPrepareScheduled++;
            }

            m_PerfPreviousWaitTicks += afterPrevious - started;
            m_PerfSetupScheduleTicks += finished - afterPrevious;

            if (m_PerfPrepareUpdates < 256)
            {
                return;
            }

            double ms = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            CS2Shared.RiverMochi.LogUtils.Info(
                "[NCF-PERF-PREPARE] " +
                $"updates={m_PerfPrepareUpdates} " +
                $"scheduled={m_PerfPrepareScheduled} " +
                $"capped={m_PerfCappedSnapshots} " +
                $"expanded={m_PerfExpandedLimits} " +
                $"candidateLimit={m_CandidateLimit} " +
                $"zeroYieldStreak={m_ZeroYieldStreak} zeroYieldSkips={m_PerfZeroYieldSkips} " +
                $"previousWaitMs={(m_PerfPreviousWaitTicks * ms):F1} " +
                $"setupScheduleMs={(m_PerfSetupScheduleTicks * ms):F1}");

            m_PerfPrepareUpdates = 0;
            m_PerfPrepareScheduled = 0;
            m_PerfCappedSnapshots = 0;
            m_PerfExpandedLimits = 0;
            m_PerfZeroYieldSkips = 0;
            m_PerfPreviousWaitTicks = 0;
            m_PerfSetupScheduleTicks = 0;
        }
#endif

        public override int GetUpdateInterval(SystemUpdatePhase phase)
        {
            return 262144 /
                (HouseholdBehaviorSystem.kUpdatesPerDay * 16);
        }

        // The replacement household system runs every 128 frames.
        // Only compatibility subclasses override this connection.
        protected virtual CommercialBalanceSystem ResolveBalanceSystem()
        {
            return World.GetOrCreateSystemManaged<CommercialBalanceSystem>();
        }

        protected virtual bool ShouldRunWithActiveHouseholdSystem()
        {
            return !HouseholdBehaviorCompatibility.IsReplacementActive;
        }

        protected override void OnCreate()
        {
            base.OnCreate();

            m_SimulationSystem = World.GetOrCreateSystemManaged<SimulationSystem>();
            m_HouseholdQuery =
                GetEntityQuery(
                    new EntityQueryDesc
                    {
                        All =
                            new ComponentType[]
                            {
                                ComponentType.ReadOnly<Game.Citizens.HouseholdNeed>(),
                                ComponentType.ReadOnly<Game.Citizens.Household>(),
                                ComponentType.ReadOnly<Game.Citizens.HouseholdCitizen>(),
                                ComponentType.ReadOnly<Game.Economy.Resources>(),
                                ComponentType.ReadOnly<Game.Buildings.PropertyRenter>(),
                                ComponentType.ReadOnly<UpdateFrame>(),
                            },

                        None =
                            new ComponentType[]
                            {
                                ComponentType.ReadOnly<Game.Citizens.TouristHousehold>(),
                                ComponentType.ReadOnly<Game.Citizens.HomelessHousehold>(),
                                ComponentType.ReadOnly<Game.Agents.MovingAway>(),
                                ComponentType.ReadOnly<Game.Common.Deleted>(),
                                ComponentType.ReadOnly<Game.Tools.Temp>(),
                            },
                    });

            m_ReadyHouseholds = new NativeList<Entity>(kMaximumSnapshotCandidates, Allocator.Persistent);

            RequireForUpdate(m_HouseholdQuery);
        }

        protected override void OnDestroy()
        {
            m_SnapshotJob.Complete();

            if (m_ReadyHouseholds.IsCreated)
            {
                m_ReadyHouseholds.Dispose();
            }

            base.OnDestroy();
        }

        protected override void OnGameLoaded(Context serializationContext)
        {
            base.OnGameLoaded(serializationContext);

            m_SnapshotJob.Complete();
            m_ReadyHouseholds.Clear();
            m_CapturedSimulationFrame = uint.MaxValue;
            m_CandidateLimit = kInitialSnapshotCandidates;
            m_LastCapturedLimit = kInitialSnapshotCandidates;
            m_WasLowWarningMode = false;
            m_ZeroYieldStreak = 0;
            m_ZeroYieldSkipsRemaining = 0;
            m_ZeroYieldProbeCount = 0;

            // All mods have registered by city load, regardless of OnLoad order.
            if (GetType() == typeof(CommercialBalancePrepareSystem))
            {
                HouseholdBehaviorCompatibility.TryRegister(World);
            }
#if DEBUG || NCF_PERF_TEST
            m_PerfPrepareUpdates = 0;
            m_PerfPrepareScheduled = 0;
            m_PerfCappedSnapshots = 0;
            m_PerfExpandedLimits = 0;
            m_PerfZeroYieldSkips = 0;
            m_PerfPreviousWaitTicks = 0;
            m_PerfSetupScheduleTicks = 0;
#endif
        }

        protected override void OnUpdate()
        {
            if (GetType() == typeof(CommercialBalancePrepareSystem) &&
                HouseholdBehaviorCompatibility.NeedsRegistration)
            {
                HouseholdBehaviorCompatibility.TryRegister(World);
            }

            if (!ShouldRunWithActiveHouseholdSystem())
            {
                return;
            }
#if NCF_PERF_TEST
            if (!Mod.HouseholdCorrectionEnabled)
            {
                m_SnapshotJob.Complete();
                m_ReadyHouseholds.Clear();
                m_CapturedSimulationFrame = uint.MaxValue;
                m_ZeroYieldStreak = 0;
                m_ZeroYieldSkipsRemaining = 0;
                m_ZeroYieldProbeCount = 0;
                m_CandidateLimit = m_WasLowWarningMode
                    ? kLowWarningSnapshotCandidates : kInitialSnapshotCandidates;
                return;
            }
#endif
#if DEBUG || NCF_PERF_TEST
            long perfStart = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
            m_SnapshotJob.Complete();
#if DEBUG || NCF_PERF_TEST
            if (m_CapturedSimulationFrame != uint.MaxValue &&
                m_ReadyHouseholds.Length == m_LastCapturedLimit)
            {
                m_PerfCappedSnapshots++;
            }

            long perfAfterPrevious = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
            m_ReadyHouseholds.Clear();
            m_CapturedSimulationFrame = uint.MaxValue;

            // Resolve lazily: both systems are initialized before simulation,
            // avoiding recursive creation during OnCreate.
            if (m_BalanceSystem == null)
            {
                m_BalanceSystem = ResolveBalanceSystem();
            }

            // Skip expensive snapshots when corrective demand is low.
            if (!m_BalanceSystem.ShouldCaptureHouseholds())
            {
#if DEBUG || NCF_PERF_TEST
                RecordPreparePerf(perfStart, perfAfterPrevious, false);
#endif
                return;
            }

            // In healthy cities, use a smaller initial candidate prefix.
            // If this cannot use the available correction budget, the
            // existing ReportCorrectionResult logic expands it automatically.
            bool lowWarningMode = m_BalanceSystem.IsLowWarningMode;
            if (lowWarningMode != m_WasLowWarningMode)
            {
                m_WasLowWarningMode = lowWarningMode;
                m_CandidateLimit = lowWarningMode
                    ? kLowWarningSnapshotCandidates
                    : kInitialSnapshotCandidates;
                m_ZeroYieldStreak = 0;
                m_ZeroYieldSkipsRemaining = 0;
                m_ZeroYieldProbeCount = 0;
            }

            if (m_ZeroYieldSkipsRemaining > 0)
            {
                m_ZeroYieldSkipsRemaining--;
#if DEBUG || NCF_PERF_TEST
                m_PerfZeroYieldSkips++;
                RecordPreparePerf(perfStart, perfAfterPrevious, false);
#endif
                return;
            }

            uint simulationFrame = m_SimulationSystem.frameIndex;

            uint updateFrame =
                SimulationUtils.GetUpdateFrameWithInterval(
                    simulationFrame,
                    (uint)GetUpdateInterval(SystemUpdatePhase.GameSimulation),
                    16);

            m_HouseholdQuery.SetSharedComponentFilter(new UpdateFrame(updateFrame));

            // Recheck these candidates after vanilla has processed them.
            CaptureReadyHouseholdsJob job =
                new()
                {
                    m_EntityType = SystemAPI.GetEntityTypeHandle(),

                    m_HouseholdNeedType =
                        SystemAPI.GetComponentTypeHandle<Game.Citizens.HouseholdNeed>(
                            isReadOnly: true),

                    m_ReadyHouseholds = m_ReadyHouseholds,
                    m_MaxCandidates = m_CandidateLimit,
                };

            m_SnapshotJob = job.ScheduleByRef(m_HouseholdQuery, Dependency);
            Dependency = m_SnapshotJob;

            m_CapturedSimulationFrame = simulationFrame;
            m_LastCapturedLimit = m_CandidateLimit;
#if DEBUG || NCF_PERF_TEST
            RecordPreparePerf(perfStart, perfAfterPrevious, true);
#endif
        }

        // Vanilla 1.7 creates needs without the old retail probability throttle.
        // An unused budget alone is no longer evidence that a larger scan helps.
        internal void ReportCorrectionResult(int injectedNeeds, bool remainingBudget)
        {
            if (m_CapturedSimulationFrame == uint.MaxValue)
            {
                return;
            }

            int initialLimit = m_WasLowWarningMode
                ? kLowWarningSnapshotCandidates : kInitialSnapshotCandidates;
            if (injectedNeeds == 0 && remainingBudget)
            {
                // Occasionally search beyond the small prefix, so a city with
                // eligible households later in a bucket can recover. Seventeen
                // probes avoids aliasing this wider search to a power-of-two bucket.
                m_ZeroYieldProbeCount = (m_ZeroYieldProbeCount + 1) % 17;
                m_CandidateLimit = m_ZeroYieldProbeCount == 0
                    ? kMaximumSnapshotCandidates : initialLimit;
                m_ZeroYieldStreak = System.Math.Min(9, m_ZeroYieldStreak + 1);
                int stage = m_ZeroYieldStreak / 3;
                // Keep probing. Skip 2/4/8 eligible passes after 3/6/9 empty
                // results; the odd probe period avoids locking to one bucket.
                m_ZeroYieldSkipsRemaining = stage == 0 ? 0 : 1 << stage;
                return;
            }

            m_ZeroYieldStreak = 0;
            m_ZeroYieldSkipsRemaining = 0;
            m_ZeroYieldProbeCount = 0;
            if (!remainingBudget)
            {
                m_CandidateLimit = initialLimit;
                return;
            }

            if (m_ReadyHouseholds.Length < m_LastCapturedLimit ||
                m_CandidateLimit >= kMaximumSnapshotCandidates)
            {
                return;
            }

            m_CandidateLimit = System.Math.Min(
                kMaximumSnapshotCandidates, m_CandidateLimit * 2);
#if DEBUG || NCF_PERF_TEST
            m_PerfExpandedLimits++;
#endif
        }

        internal NativeArray<Entity> CompleteAndGetSnapshot(uint simulationFrame)
        {
            if (m_CapturedSimulationFrame != simulationFrame)
            {
                return default;
            }

            m_SnapshotJob.Complete();

            return m_ReadyHouseholds.AsArray();
        }

        [BurstCompile]
        private struct CaptureReadyHouseholdsJob : IJobChunk
        {
            [ReadOnly]
            public EntityTypeHandle m_EntityType;

            [ReadOnly]
            public ComponentTypeHandle<Game.Citizens.HouseholdNeed> m_HouseholdNeedType;

            public NativeList<Entity> m_ReadyHouseholds;

            public int m_MaxCandidates;

            public void Execute(
                in ArchetypeChunk chunk,
                int unfilteredChunkIndex,
                bool useEnabledMask,
                in v128 chunkEnabledMask)
            {
                // The job is sequential; once full, skip subsequent chunks.
                if (m_ReadyHouseholds.Length >= m_MaxCandidates)
                {
                    return;
                }

                NativeArray<Entity> entities = chunk.GetNativeArray(m_EntityType);

                NativeArray<Game.Citizens.HouseholdNeed> needs =
                    chunk.GetNativeArray(ref m_HouseholdNeedType);

                ChunkEntityEnumerator enumerator =
                    new(
                        useEnabledMask,
                        chunkEnabledMask,
                        chunk.Count);

                while (enumerator.NextEntityIndex(out int i))
                {
                    // Only snapshot households without a shopping need.
                    if (needs[i].m_Resource != Game.Economy.Resource.NoResource)
                    {
                        continue;
                    }

                    // Vanilla gets first chance to use household resources.
                    m_ReadyHouseholds.AddNoResize(entities[i]);

                    if (m_ReadyHouseholds.Length >= m_MaxCandidates)
                    {
                        return;
                    }
                }
            }
        }
    }
}
