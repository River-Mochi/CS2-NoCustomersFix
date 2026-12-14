// <copyright file="LeisureBalanceSystem.cs" company="River-Mochi">
// Copyright (c) 2026 River-Mochi. All rights reserved.
// Licensed under the GNU General Public License v3.0 or later,
// with the Cities: Skylines II Linking Exception.
// See LICENSE and LICENSE-EXCEPTION in the project root.
// This notice MUST be kept with copies or substantial portions of this code.
// ================= </copyright> ======================

// File: Systems/LeisureBalanceSystem.cs
// Purpose: Preventive adaptive vanilla Leisure demand for commercial NEC pressure.

using Colossal.Serialization.Entities;

using CS2Shared.RiverMochi;

using Game;
using Game.Economy;
using Game.Prefabs;

using Unity.Entities;
using Unity.Mathematics;

namespace NoCustomersFix.Systems
{
    /// <summary>
    /// Preventively adjusts vanilla Leisure demand when Entertainment,
    /// Meals, or Recreation businesses approach NEC pressure.
    ///
    /// NCF does not select destinations and does not create paths.
    /// Vanilla CitizenBehaviorSystem, LeisureSystem, and pathfinding continue
    /// to handle Leisure decisions, destination selection, travel, and spending.
    /// </summary>
    public partial class LeisureBalanceSystem : GameSystemBase
    {
        // Begin helping well before vanilla's ~90% unused-Service NEC trigger.
        private const float kMediumPressureRatio = 0.82f;
        private const float kStrongPressureRatio = 0.89f;

        // One struggling shop should not trigger the strongest citywide boost.
        // Require at least two shops and 25% of eligible Leisure businesses.
        private const int kMinimumStrongShops = 2;
        private const int kStrongShareDivisor = 4;

        // Match vanilla's physical-stock requirement for NEC.
        private const int kMinimumStock = 200;

        private const int kPressureScanInterval = 256;

        private EntityQuery m_LeisureParametersQuery;

        private Entity m_ParametersEntity = Entity.Null;

        private int m_BaselineFactor;
        private int m_LastAppliedFactor;

        private bool m_HasBaseline;
        private bool m_AppliedByUs;

        // The other four levers each track their own writer. This one did
        // not, so it re-based on whatever a second mod wrote and scaled that
        // again: 128 -> NCF 24 -> their 64 -> NCF 12.
        private bool m_YieldRandomFactorToExternal;

#if NCF_PERF_TEST
        private const int kPerfLeisureLogScans = 64;
        private int m_PerfLeisureScans;
        private int m_PerfMediumScans;
        private int m_PerfStrongScans;
        private int m_PerfStrongPressureScans;
        private long m_PerfLeisureScanTicks;
        private long m_PerfEligibleLeisureShops;
        private long m_PerfMediumLeisureShops;
        private long m_PerfStrongLeisureShops;
#endif

#if DEBUG
        private int m_LastLoggedMedium = -1;
        private int m_LastLoggedStrong = -1;
        private int m_LastLoggedFactor = -1;
        private int m_LastLoggedCommercialWarnings = -1;
#endif

        private struct LeisurePressure
        {
            public int EligibleCount;
            public int MediumCount;
            public int StrongCount;

            public int TotalCommercialWarnings;
            public int LeisureWarnings;
            public int EntertainmentWarnings;
            public int MealsWarnings;
            public int RecreationWarnings;
            public int LodgingWarnings;
            public int RetailWarnings;
            public int VehicleWarnings;
            public int OfficeWarnings;
            public int OtherWarnings;

            public float MaxUnusedRatio;

            // Citywide unused Service across the eligible Leisure companies.
            // One number per scan shows whether the backlog is actually
            // draining, which per-company snapshots alone cannot settle.
            public long ServiceSum;
            public long MaxServiceSum;
        }

        public override int GetUpdateInterval(SystemUpdatePhase phase)
        {
            return kPressureScanInterval;
        }

        protected override void OnCreate()
        {
            base.OnCreate();

            m_LeisureParametersQuery =
                GetEntityQuery(
                    ComponentType.ReadWrite<LeisureParametersData>());
            CreateDestinationBiasQueries();
            m_LeisureConfigQuery =
                GetEntityQuery(
                    ComponentType.ReadWrite<LeisureConfigData>());

#if NCF_PERF_TEST
            m_TargetTimeSystem =
                World.GetOrCreateSystemManaged<Game.Simulation.TimeSystem>();
            CreateTouristDiagnosticQuery();
            CreateCandidateTraceQueries();
#endif
            RequireForUpdate(m_LeisureParametersQuery);
        }

        protected override void OnGameLoaded(Context serializationContext)
        {
            base.OnGameLoaded(serializationContext);

#if NCF_PERF_TEST
            LogUtils.Info(
                "[NCF-LEISURE-RELOAD] " +
                $"ownedBeforeLoad={m_AppliedByUs} " +
                $"baselineBeforeLoad={m_BaselineFactor} " +
                $"lastAppliedBeforeLoad={m_LastAppliedFactor}");
#endif
            RestoreBaselineIfOwned();
            RestoreDestinationBiasIfOwned();
            RestoreWellbeingThresholdIfOwned();
            RestoreCounterThreshold();
            RestoreBreakEvenOccupancy();
            ResetState();
            ResetDestinationBiasState();
            ResetWellbeingThresholdState();
            ResetCounterThreshold();
            ResetBreakEvenOccupancy();
#if NCF_PERF_TEST
            ResetTargetDiagnostics();
            m_PerfLeisureScans = 0;
            m_PerfMediumScans = 0;
            m_PerfStrongScans = 0;
            m_PerfStrongPressureScans = 0;
            m_PerfLeisureScanTicks = 0;
            m_PerfEligibleLeisureShops = 0;
            m_PerfMediumLeisureShops = 0;
            m_PerfStrongLeisureShops = 0;
#endif
        }

        protected override void OnDestroy()
        {
            RestoreBaselineIfOwned();
            RestoreDestinationBiasIfOwned();
            RestoreWellbeingThresholdIfOwned();
            RestoreCounterThreshold();
            RestoreBreakEvenOccupancy();

            base.OnDestroy();
        }

        protected override void OnUpdate()
        {
#if NCF_PERF_TEST
            if (!Mod.LeisureDestinationBiasEnabled)
            {
                RestoreDestinationBiasIfOwned();
                ResetDestinationBiasState();
            }

            if (!Mod.LeisureBoostEnabled)
            {
                // Restore the vanilla factor when disabled in a loaded city.
                RestoreBaselineIfOwned();
                RestoreWellbeingThresholdIfOwned();
                RestoreCounterThreshold();
                RestoreBreakEvenOccupancy();
                ResetState();
                ResetWellbeingThresholdState();
                ResetCounterThreshold();
                ResetBreakEvenOccupancy();
                // Keep the hourly read-only comparison available in OFF mode.
                if (!IsTargetDiagnosticHourDue() &&
                    !Mod.LeisureDestinationBiasEnabled)
                {
                    return;
                }
            }

#endif
            if (m_LeisureParametersQuery.CalculateEntityCount() != 1)
            {
                return;
            }

            Entity parametersEntity = m_LeisureParametersQuery.GetSingletonEntity();

            LeisureParametersData parameters =
                EntityManager.GetComponentData<LeisureParametersData>(
                    parametersEntity);

            int currentFactor = parameters.m_LeisureRandomFactor;

            RefreshBaseline(parametersEntity, currentFactor);

            if (!m_HasBaseline ||
                m_BaselineFactor <= 0)
            {
                return;
            }

#if NCF_PERF_TEST
            long scanStart = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
#if NCF_PERF_TEST
            BeginTargetDiagnostics();
#endif
            LeisurePressure pressure = ScanLeisurePressure();
            ApplyDestinationBias(pressure);
            ApplyWellbeingThreshold(pressure);
            ApplyCounterThreshold(pressure);
            ApplyBreakEvenOccupancy(pressure);
#if NCF_PERF_TEST
            RecordLeisureScan(System.Diagnostics.Stopwatch.GetTimestamp() - scanStart, pressure);
#endif

            int desiredFactor = CalculateDesiredFactor(pressure);

            if (m_YieldRandomFactorToExternal)
            {
                // Hands off this one value only. Wellbeing, counter,
                // occupancy and the pathfind values keep their own owners.
                desiredFactor = currentFactor;
            }

#if NCF_PERF_TEST
            if (!Mod.LeisureBoostEnabled)
            {
                desiredFactor = currentFactor;
            }
            EndTargetDiagnostics(pressure, currentFactor, desiredFactor);
#endif
#if DEBUG
            LogState(
                pressure,
                currentFactor,
                desiredFactor);
#endif

            if (desiredFactor == currentFactor)
            {
                if (desiredFactor == m_BaselineFactor)
                {
                    m_AppliedByUs = false;
                }

                m_LastAppliedFactor = currentFactor;

                return;
            }

            parameters.m_LeisureRandomFactor = desiredFactor;

            EntityManager.SetComponentData(
                parametersEntity,
                parameters);

            m_LastAppliedFactor = desiredFactor;
            m_AppliedByUs = desiredFactor != m_BaselineFactor;
        }

#if NCF_PERF_TEST
        private void RecordLeisureScan(long elapsedTicks, LeisurePressure pressure)
        {
            m_PerfLeisureScans++;
            m_PerfLeisureScanTicks += elapsedTicks;
            m_PerfEligibleLeisureShops += pressure.EligibleCount;
            m_PerfMediumLeisureShops += pressure.MediumCount;
            m_PerfStrongLeisureShops += pressure.StrongCount;
            if (pressure.StrongCount > 0)
            {
                m_PerfStrongPressureScans++;
            }

            if (ShouldUseStrongMode(pressure))
            {
                m_PerfStrongScans++;
            }
            else if (pressure.StrongCount > 0 || pressure.MediumCount > 0)
            {
                m_PerfMediumScans++;
            }

            if (m_PerfLeisureScans < kPerfLeisureLogScans)
            {
                return;
            }

            double ms = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            LogUtils.Info(
                "[NCF-PERF-LEISURE] " +
                $"scans={m_PerfLeisureScans} " +
                $"scanMs={(m_PerfLeisureScanTicks * ms):F1} " +
                $"avgEligibleShops={m_PerfEligibleLeisureShops / m_PerfLeisureScans} " +
                $"avgMediumShops={m_PerfMediumLeisureShops / m_PerfLeisureScans} " +
                $"avgStrongShops={m_PerfStrongLeisureShops / m_PerfLeisureScans} " +
                $"mediumScans={m_PerfMediumScans} " +
                $"strongScans={m_PerfStrongScans} " +
                $"strongPressureScans={m_PerfStrongPressureScans} " +
                // Last scan in this window, not an average or extra scan.
                $"warningsSample={pressure.TotalCommercialWarnings} " +
                $"leisureWarnings={pressure.LeisureWarnings} " +
                $"entertainmentWarnings={pressure.EntertainmentWarnings} " +
                $"mealsWarnings={pressure.MealsWarnings} " +
                $"recreationWarnings={pressure.RecreationWarnings} " +
                $"hotelWarnings={pressure.LodgingWarnings} " +
                $"retailWarnings={pressure.RetailWarnings} " +
                $"vehicleWarnings={pressure.VehicleWarnings} " +
                $"officeWarnings={pressure.OfficeWarnings} " +
                $"otherWarnings={pressure.OtherWarnings}");
            m_PerfLeisureScans = 0;
            m_PerfLeisureScanTicks = 0;
            m_PerfEligibleLeisureShops = 0;
            m_PerfMediumLeisureShops = 0;
            m_PerfStrongLeisureShops = 0;
            m_PerfMediumScans = 0;
            m_PerfStrongScans = 0;
            m_PerfStrongPressureScans = 0;
        }
#endif

        private static bool ShouldUseStrongMode(LeisurePressure pressure)
        {
            return pressure.StrongCount >= kMinimumStrongShops &&
                pressure.StrongCount * kStrongShareDivisor >= pressure.EligibleCount;
        }

        private int CalculateDesiredFactor(LeisurePressure pressure)
        {
            // The seek roll is chance = leisureWellbeingDeficit / factor, so a
            // smaller factor sends more of the citizens who already want
            // leisure out of the door instead of onto a cooldown. It cannot
            // invent demand: a citizen at or above the wellbeing threshold
            // never seeks whatever this is set to.
            //
            // Strong (18.75% of baseline) only for widespread Leisure
            // pressure. With the 1.7 default of 128 this is 24, so a citizen
            // carrying a deficit of 10 rolls 41.7% against vanilla's 7.8%.
            // Only the seek roll is affected here; the paired gates are
            // handled by the partials. Vanilla cooldowns and travel rules
            // remain in effect, and the separate physical-trip gate in
            // CitizenBehaviorSystem still turns most seekers away, so this
            // buys trips at well under the headline ratio.
            if (ShouldUseStrongMode(pressure))
            {
                return math.max(1, (m_BaselineFactor * 3) / 16);
            }

            // Any struggling Leisure company still gets preventive help.
            // Medium uses 62.5% of the baseline (80 with the 1.7 default of
            // 128). The backlog tail is drained in this mode, so it carries
            // more than a token easing, but it stays well above strong.
            if (pressure.StrongCount > 0 || pressure.MediumCount > 0)
            {
                return math.max(1, (m_BaselineFactor * 5) / 8);
            }

            return m_BaselineFactor;
        }

        private LeisurePressure ScanLeisurePressure()
        {
            ComponentLookup<Game.Companies.ServiceCompanyData>
                serviceCompanyDatas =
                    SystemAPI.GetComponentLookup<
                        Game.Companies.ServiceCompanyData>(
                            true);

            ComponentLookup<IndustrialProcessData>
                processDatas =
                    SystemAPI.GetComponentLookup<
                        IndustrialProcessData>(
                            true);

            BufferLookup<Game.Economy.Resources>
                resources =
                    SystemAPI.GetBufferLookup<
                        Game.Economy.Resources>(
                            true);
#if DEBUG || NCF_PERF_TEST
            ComponentLookup<Game.Companies.LodgingProvider> lodgingProviders =
                SystemAPI.GetComponentLookup<Game.Companies.LodgingProvider>(true);

            BufferLookup<Game.Buildings.Renter> hotelRenters =
                SystemAPI.GetBufferLookup<Game.Buildings.Renter>(true);
#endif



            LeisurePressure pressure = default;

            foreach ((
                RefRO<Game.Companies.ServiceAvailable> serviceRef,
                RefRO<Game.Companies.CompanyNotifications> notificationsRef,
                RefRO<PrefabRef> prefabRef,
                Entity company) in
                SystemAPI
                    .Query<
                        RefRO<Game.Companies.ServiceAvailable>,
                        RefRO<Game.Companies.CompanyNotifications>,
                        RefRO<PrefabRef>>()
                    .WithAll<Game.Companies.CommercialCompany>()
                    .WithNone<
                        Game.Common.Deleted,
                        Game.Tools.Temp>()
                    .WithEntityAccess())
            {
                Entity prefab = prefabRef.ValueRO.m_Prefab;

                if (!serviceCompanyDatas.HasComponent(prefab) ||
                    !processDatas.HasComponent(prefab))
                {
                    continue;
                }

                Resource resource =
                    processDatas[prefab]
                        .m_Output.m_Resource;

                bool hasWarning =
                    notificationsRef.ValueRO.m_NoCustomersEntity !=
                    Entity.Null;

                // DEBUG accounting covers all commercial NEC categories,
                // not only Leisure, so the citywide icon count can be explained.
                if (hasWarning)
                {
                    pressure.TotalCommercialWarnings++;

                    if (resource == Resource.Lodging)
                    {
                        pressure.LodgingWarnings++;
                    }
                    else if (resource == Resource.Vehicles)
                    {
                        pressure.VehicleWarnings++;
                    }
                    else if (resource == Resource.Entertainment)
                    {
                        pressure.LeisureWarnings++;
                        pressure.EntertainmentWarnings++;
                    }
                    else if (resource == Resource.Meals)
                    {
                        pressure.LeisureWarnings++;
                        pressure.MealsWarnings++;
                    }
                    else if (resource == Resource.Recreation)
                    {
                        pressure.LeisureWarnings++;
                        pressure.RecreationWarnings++;
                    }
                    else if (EconomyUtils.IsOfficeResource(resource))
                    {
                        pressure.OfficeWarnings++;
                    }
                    else if (resource != Resource.NoResource)
                    {
                        pressure.RetailWarnings++;
                    }
                    else
                    {
                        pressure.OtherWarnings++;
                    }

#if NCF_PERF_TEST
                    // Reuse this scan; log only once per in-game hour.
                    if (m_RecordTargetDiagnostics &&
                        (resource == Resource.Entertainment ||
                         resource == Resource.Recreation ||
                         resource == Resource.Meals ||
                         resource == Resource.Lodging))
                    {
                        int diagnosticStock = resources.HasBuffer(company)
                            ? EconomyUtils.GetResources(resource, resources[company])
                            : -1;

                        int freeRooms = resource == Resource.Lodging &&
                            lodgingProviders.HasComponent(company)
                                ? lodgingProviders[company].m_FreeRooms
                                : -1;

                        int occupiedRooms = resource == Resource.Lodging &&
                            hotelRenters.HasBuffer(company)
                                ? hotelRenters[company].Length
                                : -1;

                        LogTargetWarning(
                            resource, company,
                            notificationsRef.ValueRO.m_NoCustomersEntity,
                            serviceRef.ValueRO.m_ServiceAvailable,
                            serviceCompanyDatas[prefab].m_MaxService,
                            diagnosticStock, freeRooms, occupiedRooms);
                    }
#endif
                }

               // Lodging is handled separately by HotelBalanceSystem.
                if (resource == Resource.Lodging)
                {
                #if DEBUG
                    if (hasWarning)
                    {
                        Entity building =
                            notificationsRef.ValueRO.m_NoCustomersEntity;

                        Game.Companies.ServiceCompanyData data =
                            serviceCompanyDatas[prefab];

                        float unused = data.m_MaxService > 0
                            ? 100f * serviceRef.ValueRO.m_ServiceAvailable /
                              data.m_MaxService
                            : 0f;

                        int freeRooms = lodgingProviders.HasComponent(company)
                            ? lodgingProviders[company].m_FreeRooms
                            : -1;

                        int occupiedRooms = hotelRenters.HasBuffer(company)
                            ? hotelRenters[company].Length
                            : -1;

                        int hotelStock = resources.HasBuffer(company)
                            ? EconomyUtils.GetResources(
                                Resource.Lodging, resources[company])
                            : -1;

                        LogUtils.Info(
                            $"[NCF-HOTEL] building={building.Index}:{building.Version} " +
                            $"company={company.Index}:{company.Version} " +
                            $"unusedService={unused:F1}% " +
                            $"occupied={occupiedRooms} free={freeRooms} stock={hotelStock}");
                    }
                #endif
                    continue;
                }

                // Only these resources participate in Leisure pressure tuning.
                if (resource != Resource.Entertainment &&
                    resource != Resource.Meals &&
                    resource != Resource.Recreation)
                {
                    continue;
                }

                // We need the company's resource buffer only from this point
                // onward because the Leisure stock check uses it.
                if (!resources.HasBuffer(company))
                {
                    continue;
                }

                int stock =
                    EconomyUtils.GetResources(
                        resource,
                        resources[company]);

                if (stock <= kMinimumStock)
                {
                    continue;
                }

                Game.Companies.ServiceCompanyData serviceData =
                    serviceCompanyDatas[prefab];

                if (serviceData.m_MaxService <= 0)
                {
                    continue;
                }

                // Count eligible businesses for the citywide pressure share.
                // This uses the existing scan; no second company pass.
                pressure.EligibleCount++;
                float unusedRatio =
                    math.saturate(
                        (float)serviceRef.ValueRO.m_ServiceAvailable /
                        serviceData.m_MaxService);

                pressure.MaxUnusedRatio =
                    math.max(
                        pressure.MaxUnusedRatio,
                        unusedRatio);

                pressure.ServiceSum +=
                    math.clamp(
                        serviceRef.ValueRO.m_ServiceAvailable,
                        0,
                        serviceData.m_MaxService);
                pressure.MaxServiceSum += serviceData.m_MaxService;

                if (unusedRatio >= kStrongPressureRatio)
                {
                    pressure.StrongCount++;
                }
                else if (unusedRatio >= kMediumPressureRatio)
                {
                    pressure.MediumCount++;
                }
            }

            return pressure;
        }

        private void RefreshBaseline(
            Entity parametersEntity,
            int currentFactor)
        {
            if (!m_HasBaseline ||
                parametersEntity != m_ParametersEntity)
            {
                m_ParametersEntity = parametersEntity;
                m_BaselineFactor = currentFactor;
                m_LastAppliedFactor = currentFactor;
                m_HasBaseline = true;
                m_AppliedByUs = false;
                m_YieldRandomFactorToExternal = false;

                return;
            }

            if (m_YieldRandomFactorToExternal)
            {
                return;
            }

            if (m_AppliedByUs)
            {
                if (currentFactor == m_LastAppliedFactor)
                {
                    return;
                }

                // Another writer took it over. Back off for the session.
                m_BaselineFactor = currentFactor;
                m_LastAppliedFactor = currentFactor;
                m_AppliedByUs = false;
                m_YieldRandomFactorToExternal = true;
                LogUtils.Info(
                    "[NCF-LEISURE] yielding random factor to external " +
                    $"value={currentFactor}");

                return;
            }

            if (currentFactor != m_BaselineFactor)
            {
                // Changed while NCF was idle: still not ours to scale.
                m_BaselineFactor = currentFactor;
                m_LastAppliedFactor = currentFactor;
                m_YieldRandomFactorToExternal = true;
                LogUtils.Info(
                    "[NCF-LEISURE] yielding random factor to external " +
                    $"value={currentFactor}");
            }
        }

        private void RestoreBaselineIfOwned()
        {
            if (!m_HasBaseline ||
                !m_AppliedByUs ||
                m_ParametersEntity == Entity.Null ||
                !EntityManager.Exists(m_ParametersEntity) ||
                !EntityManager.HasComponent<
                    LeisureParametersData>(
                        m_ParametersEntity))
            {
                return;
            }

            LeisureParametersData parameters =
                EntityManager.GetComponentData<
                    LeisureParametersData>(
                        m_ParametersEntity);

            // Restore only if the value is still the one NCF applied.
            // Never overwrite a later change made by another mod.
            if (parameters.m_LeisureRandomFactor ==
                m_LastAppliedFactor)
            {
                parameters.m_LeisureRandomFactor = m_BaselineFactor;

                EntityManager.SetComponentData(
                    m_ParametersEntity,
                    parameters);
            }

            m_AppliedByUs = false;
        }

#if DEBUG
        private void LogState(
            LeisurePressure pressure,
            int currentFactor,
            int desiredFactor)
        {
            if (m_LastLoggedMedium == pressure.MediumCount &&
                m_LastLoggedStrong == pressure.StrongCount &&
                m_LastLoggedFactor == desiredFactor &&
                m_LastLoggedCommercialWarnings ==
                    pressure.TotalCommercialWarnings)
            {
                return;
            }

            m_LastLoggedMedium = pressure.MediumCount;
            m_LastLoggedStrong = pressure.StrongCount;
            m_LastLoggedFactor = desiredFactor;
            m_LastLoggedCommercialWarnings =
                pressure.TotalCommercialWarnings;

            string mode =
                ShouldUseStrongMode(pressure)
                    ? "strong"
                    : pressure.StrongCount > 0 || pressure.MediumCount > 0
                        ? "medium"
                        : "vanilla";

            LogUtils.Info(
                "[NCF-LEISURE] " +
                $"mode={mode} " +
                $"medium={pressure.MediumCount} " +
                $"strong={pressure.StrongCount} " +
                $"eligible={pressure.EligibleCount} " +
                $"commercialWarnings={pressure.TotalCommercialWarnings} " +
                $"leisureWarnings={pressure.LeisureWarnings} " +
                $"ent={pressure.EntertainmentWarnings} " +
                $"meals={pressure.MealsWarnings} " +
                $"rec={pressure.RecreationWarnings} " +
                $"lodging={pressure.LodgingWarnings} " +
                $"retail={pressure.RetailWarnings} " +
                $"vehicle={pressure.VehicleWarnings} " +
                $"office={pressure.OfficeWarnings} " +
                $"other={pressure.OtherWarnings} " +
                $"maxUnused={pressure.MaxUnusedRatio * 100f:F1}% " +
                $"randomFactor={currentFactor}->{desiredFactor} " +
                $"baseline={m_BaselineFactor}");
        }
#endif

        private void ResetState()
        {
            m_ParametersEntity = Entity.Null;
            m_BaselineFactor = 0;
            m_LastAppliedFactor = 0;
            m_HasBaseline = false;
            m_AppliedByUs = false;
            m_YieldRandomFactorToExternal = false;

#if DEBUG
            m_LastLoggedMedium = -1;
            m_LastLoggedStrong = -1;
            m_LastLoggedFactor = -1;
            m_LastLoggedCommercialWarnings = -1;
#endif
        }
    }
}
