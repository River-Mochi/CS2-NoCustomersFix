// <copyright file="LeisureBalanceSystem.Diagnostics.cs" company="River-Mochi">
// Copyright (c) 2026 River-Mochi. All rights reserved.
// Licensed under the GNU General Public License v3.0 or later,
// with the Cities: Skylines II Linking Exception.
// See LICENSE and LICENSE-EXCEPTION in the project root.
// This notice MUST be kept with copies or substantial portions of this code.
// ================= </copyright> ======================

// Reuses the existing Leisure scan for hourly Entertainment, Recreation,
// Meals, and Lodging warning details, plus hourly hotel capacity. Read-only.
#if NCF_PERF_TEST
using CS2Shared.RiverMochi;
using Game.Buildings;
using Game.Citizens;
using Game.Economy;
using Game.Prefabs;
using Game.Simulation;
using Unity.Entities;
using Unity.Mathematics;

namespace NoCustomersFix.Systems
{
    public partial class LeisureBalanceSystem
    {
        private const int kMaxTargetWarningsPerResource = 12;

        private TimeSystem m_TargetTimeSystem = null!;
        private int m_LastTargetDiagnosticHour = -1;
        private int m_TargetDiagnosticHour;
        private bool m_RecordTargetDiagnostics;
        private int m_TargetEntertainmentLogged;
        private int m_TargetRecreationLogged;
        private int m_TargetMealsLogged;
        private int m_TargetLodgingLogged;
        private VisitLocationContext m_DiagnosticLocations;
        private LeisureServiceUseContext m_DiagnosticServiceUse;
        private LeisureConfigData m_DiagnosticLeisureConfig;
        private bool m_HasDiagnosticConfig;
        private EntityQuery m_SeekingTouristQuery;

        private void CreateTouristDiagnosticQuery()
        {
            m_SeekingTouristQuery = GetEntityQuery(
                ComponentType.ReadOnly<TouristHousehold>(),
                ComponentType.ReadOnly<LodgingSeeker>(),
                ComponentType.Exclude<Game.Agents.MovingAway>(),
                ComponentType.Exclude<Game.Common.Deleted>(),
                ComponentType.Exclude<Game.Tools.Temp>());
        }

        private bool IsTargetDiagnosticHourDue()
        {
            return ((int)(m_TargetTimeSystem.normalizedTime * 24f)) % 24 !=
                m_LastTargetDiagnosticHour;
        }

        private void ResetTargetDiagnostics()
        {
            m_LastTargetDiagnosticHour = -1;
            m_RecordTargetDiagnostics = false;
            m_TargetEntertainmentLogged = 0;
            m_TargetRecreationLogged = 0;
            m_TargetMealsLogged = 0;
            m_TargetLodgingLogged = 0;
            m_HasDiagnosticConfig = false;
        }

        private void BeginTargetDiagnostics()
        {
            m_TargetDiagnosticHour =
                ((int)(m_TargetTimeSystem.normalizedTime * 24f)) % 24;
            m_RecordTargetDiagnostics =
                m_TargetDiagnosticHour != m_LastTargetDiagnosticHour;

            if (!m_RecordTargetDiagnostics)
            {
                return;
            }

            m_LastTargetDiagnosticHour = m_TargetDiagnosticHour;
            m_TargetEntertainmentLogged = 0;
            m_TargetRecreationLogged = 0;
            m_TargetMealsLogged = 0;
            m_TargetLodgingLogged = 0;
            PrepareConsumptionDiagnostics();
        }

        private void PrepareConsumptionDiagnostics()
        {
            bool hasEconomy = SystemAPI.TryGetSingleton<EconomyParameterData>(out var economy);
            bool hasLeisure = SystemAPI.TryGetSingleton<LeisureConfigData>(out var leisureConfig);
            m_HasDiagnosticConfig = hasEconomy && hasLeisure;
            if (!m_HasDiagnosticConfig)
            {
                return;
            }
            m_DiagnosticLeisureConfig = leisureConfig;

            // Use vanilla's 1.7 helpers and the same read-only lookup contexts.
            EntityManager.CompleteDependencyBeforeRO<LocationVisitor>();
            EntityManager.CompleteDependencyBeforeRO<RideVisitors>();
            EntityManager.CompleteDependencyBeforeRO<InstalledUpgrade>();
            EntityManager.CompleteDependencyBeforeRO<PropertyRenter>();
            EntityManager.CompleteDependencyBeforeRO<PrefabRef>();
            EntityManager.CompleteDependencyBeforeRO<Game.Companies.WorkProvider>();
            m_DiagnosticLocations = new VisitLocationContext
            {
                m_LocationVisitors = SystemAPI.GetBufferLookup<LocationVisitor>(true),
                m_RideVisitors = SystemAPI.GetBufferLookup<RideVisitors>(true),
                m_InstalledUpgrades = SystemAPI.GetBufferLookup<InstalledUpgrade>(true),
                m_PropertyRenters = SystemAPI.GetComponentLookup<PropertyRenter>(true),
                m_PrefabRefs = SystemAPI.GetComponentLookup<PrefabRef>(true),
                m_VisitLocationDatas = SystemAPI.GetComponentLookup<VisitLocationData>(true),
                m_AmusementRideDatas = SystemAPI.GetComponentLookup<AmusementRideData>(true),
                m_VisitLocationPerCellDatas = SystemAPI.GetComponentLookup<VisitLocationPerCellData>(true),
                m_BuildingPrefabDatas = SystemAPI.GetComponentLookup<BuildingData>(true),
                m_BuildingPropertyDatas = SystemAPI.GetComponentLookup<BuildingPropertyData>(true),
                m_MixedBuildingCompanyRentPercentage = economy.m_MixedBuildingCompanyRentPercentage,
            };
            m_DiagnosticServiceUse = new LeisureServiceUseContext
            {
                m_WorkProviders = SystemAPI.GetComponentLookup<Game.Companies.WorkProvider>(true),
                m_WorkplaceDatas = SystemAPI.GetComponentLookup<WorkplaceData>(true),
                m_ProcessDatas = SystemAPI.GetComponentLookup<IndustrialProcessData>(true),
                m_SpawnableBuildingDatas = SystemAPI.GetComponentLookup<SpawnableBuildingData>(true),
                m_ResourceDatas = SystemAPI.GetComponentLookup<ResourceData>(true),
                m_ResourcePrefabs = World.GetOrCreateSystemManaged<ResourceSystem>().GetPrefabs(),
                m_EconomyParameters = economy,
            };
        }

        private string DescribeConsumption(Entity company, Resource resource)
        {
            if (!m_HasDiagnosticConfig || !m_DiagnosticLocations.m_PrefabRefs.HasComponent(company))
            {
                return " consumptionStatus=missingConfigOrPrefab";
            }

            Entity prefab = m_DiagnosticLocations.m_PrefabRefs[company].m_Prefab;
            Entity location = LeisureUtils.GetVisitLocation(company, ref m_DiagnosticLocations.m_PropertyRenters);
            bool hasCapacity = LeisureUtils.TryGetProviderCapacity(company, prefab, location,
                ref m_DiagnosticLocations, out int capacity);
            bool hasVisitors = m_DiagnosticLocations.m_LocationVisitors.TryGetBuffer(location, out var visitors);
            int present = hasVisitors
                ? LeisureUtils.CountPresent(location, visitors, ref m_DiagnosticLocations.m_RideVisitors) : -1;
            float usePerDay = 0f;
            Entity resourcePrefab = m_DiagnosticServiceUse.m_ResourcePrefabs[resource];
            bool validUse = m_DiagnosticServiceUse.m_ResourceDatas.HasComponent(resourcePrefab) &&
                LeisureUtils.TryGetServiceUsePerDay(company, prefab, in m_DiagnosticLeisureConfig,
                    ref m_DiagnosticLocations, ref m_DiagnosticServiceUse, out usePerDay) &&
                math.isfinite(usePerDay) && usePerDay > 0f;
            string status = !hasCapacity ? "missingCapacity" : !validUse ? "missingOrZeroServiceUse" : "ok";
            return $" consumptionStatus={status} capacity={capacity} present={present} " +
                $"serviceUsePerVisitorDay={usePerDay:F2} breakEvenOccupancy={m_DiagnosticLeisureConfig.m_BreakEvenOccupancy:F3}";
        }

        private void LogTargetWarning(
            Resource resource,
            Entity company,
            Entity building,
            int serviceAvailable,
            int maxService,
            int stock,
            int freeRooms,
            int occupiedRooms)
        {
            if (!m_RecordTargetDiagnostics)
            {
                return;
            }

            if (resource == Resource.Entertainment)
            {
                if (m_TargetEntertainmentLogged++ >= kMaxTargetWarningsPerResource)
                {
                    return;
                }
            }
            else if (resource == Resource.Recreation)
            {
                if (m_TargetRecreationLogged++ >= kMaxTargetWarningsPerResource)
                {
                    return;
                }
            }
            else if (resource == Resource.Meals)
            {
                if (m_TargetMealsLogged++ >= kMaxTargetWarningsPerResource)
                {
                    return;
                }
            }
            else if (resource == Resource.Lodging)
            {
                if (m_TargetLodgingLogged++ >= kMaxTargetWarningsPerResource)
                {
                    return;
                }
            }
            else
            {
                return;
            }

            float unused = maxService > 0
                ? 100f * serviceAvailable / maxService
                : 0f;

            string roomDetails = resource == Resource.Lodging
                ? $" freeRooms={freeRooms} occupiedHouseholds={occupiedRooms} totalRooms={freeRooms + occupiedRooms}"
                : DescribeConsumption(company, resource);

            LogUtils.Info(
                "[NCF-NEC-TARGET] " +
                $"{Mod.BenchmarkModeDescription} " +
                $"hour={m_TargetDiagnosticHour:D2} resource={resource} " +
                $"building={building.Index}:{building.Version} " +
                $"company={company.Index}:{company.Version} " +
                $"unused={unused:F1}% stock={stock}" +
                roomDetails);
        }

        private void EndTargetDiagnostics(
            LeisurePressure pressure,
            int currentFactor,
            int desiredFactor)
        {
            if (!m_RecordTargetDiagnostics)
            {
                return;
            }

            LogUtils.Info(
                "[NCF-LEISURE-STATE] " +
                $"{Mod.BenchmarkModeDescription} " +
                $"hour={m_TargetDiagnosticHour:D2} " +
                $"factorBaseline={m_BaselineFactor} " +
                $"factorBefore={currentFactor} factorDesired={desiredFactor} " +
                $"eligible={pressure.EligibleCount} " +
                $"medium={pressure.MediumCount} strong={pressure.StrongCount} " +
                $"entWarnings={pressure.EntertainmentWarnings} " +
                $"recWarnings={pressure.RecreationWarnings} " +
                $"mealsWarnings={pressure.MealsWarnings} " +
                $"lodgingWarnings={pressure.LodgingWarnings} " +
                $"loggedEnt={System.Math.Min(m_TargetEntertainmentLogged, kMaxTargetWarningsPerResource)} " +
                $"loggedRec={System.Math.Min(m_TargetRecreationLogged, kMaxTargetWarningsPerResource)} " +
                $"loggedMeals={System.Math.Min(m_TargetMealsLogged, kMaxTargetWarningsPerResource)} " +
                $"loggedLodging={System.Math.Min(m_TargetLodgingLogged, kMaxTargetWarningsPerResource)}");

            LogTourismSnapshot();
            m_RecordTargetDiagnostics = false;
        }

        private void LogTourismSnapshot()
        {
            long rooms = 0;
            long occupied = 0;
            int hotels = 0;
            int largestHotel = 0;
            EntityManager.CompleteDependencyBeforeRO<Renter>();
            BufferLookup<Renter> hotelRenters = SystemAPI.GetBufferLookup<Renter>(true);
            foreach ((RefRO<Game.Companies.LodgingProvider> lodging, Entity hotel) in
                SystemAPI.Query<RefRO<Game.Companies.LodgingProvider>>()
                    .WithAll<PropertyRenter, Renter>().WithNone<Game.Common.Deleted, Game.Tools.Temp>()
                    .WithEntityAccess())
            {
                DynamicBuffer<Renter> renters = hotelRenters[hotel];
                int total = lodging.ValueRO.m_FreeRooms + renters.Length;
                rooms += total;
                occupied += renters.Length;
                largestHotel = System.Math.Max(largestHotel, total);
                hotels++;
            }

            int seekingHouseholds = m_SeekingTouristQuery.CalculateEntityCount();
            string tourism = SystemAPI.TryGetSingleton<Game.City.Tourism>(out var cityTourism)
                ? $" cachedTourists={cityTourism.m_CurrentTourists} attractiveness={cityTourism.m_Attractiveness}" +
                    $" vanillaTouristTarget={TourismSystem.GetTargetTourists(cityTourism.m_Attractiveness)}"
                : " cachedTourists=unavailable";
            LogUtils.Info("[NCF-HOTEL-CAPACITY] " + Mod.BenchmarkModeDescription +
                $" hour={m_TargetDiagnosticHour:D2} hotels={hotels} totalRooms={rooms} " +
                $"occupiedHouseholds={occupied} largestHotelRooms={largestHotel} seekingHouseholds={seekingHouseholds}" + tourism);
        }
    }
}
#endif
