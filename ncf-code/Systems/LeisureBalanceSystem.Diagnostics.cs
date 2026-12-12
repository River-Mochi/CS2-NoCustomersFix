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
using Game.Agents;
using Game.Areas;
using Game.Buildings;
using Game.Citizens;
using Game.Companies;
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
        private const int kMaxRequestedWarningsPerResource = 256;

        private TimeSystem m_TargetTimeSystem = null!;
        private int m_LastTargetDiagnosticHour = -1;
        private int m_TargetDiagnosticHour;
        private bool m_RecordTargetDiagnostics;
        private bool m_RecordOnDemandReport;
        private int m_LastReportGeneration;
        private int m_TargetEntertainmentLogged;
        private int m_TargetRecreationLogged;
        private int m_TargetMealsLogged;
        private int m_TargetLodgingLogged;
        private int m_TargetOtherLogged;
        private VisitLocationContext m_DiagnosticLocations;
        private LeisureServiceUseContext m_DiagnosticServiceUse;
        private LeisureConfigData m_DiagnosticLeisureConfig;
        private bool m_HasDiagnosticConfig;
        private float m_DiagnosticNoCustomersLimit = -1f;
        private ComponentLookup<CompanyStatisticData> m_DiagnosticStatistics;
        private EntityQuery m_SeekingTouristQuery;
        private EntityQuery m_LeisureDistrictQuery;

        private struct VenueMix
        {
            public int Shops;
            public int Warnings;
            public int CapacityKnown;
            public int TotalCapacity;
            public int VisitorCountKnown;
            public int PresentVisitors;
            public int WarningZeroVisitors;

            // Aiming check for the strong-mode destination bias: capacity and
            // occupied slots counted only at warned venues, so the report can
            // say whether trips land on the venues that need them.
            public int WarnedCapacity;
            public int WarnedPresent;

            // Signature venues carry far more visitor capacity than ordinary
            // ones, and m_CapacityPenalty scores occupancy share rather than
            // free slots, so a large venue stays attractive while a small one
            // reads as full. These two say how much of a group's capacity and
            // how many of its actual visitors sit in signature buildings, so
            // the share of customers they absorb can be compared against the
            // share of venues they represent.
            public int SignatureCapacity;
            public int SignaturePresent;
            public int PricedShops;
            public double PriceMultiplierSum;
            public double UnusedServiceSum;
            public int SignatureShops;
            public int SignatureWarnings;
            public int StaffingKnown;
            public int WorkerTargets;
            public int Employees;
        }

        // Measured on a 65-icon test city, 1.7.0f1, over an uninterrupted 95
        // minute run (simulation confirmed advancing at 5750-6950 frames per
        // real minute throughout, so none of it is idle time):
        //
        //   Recreation, standalone   meanOccupancyPct=19.4  gap=-40.6
        //   Entertainment, mixed     meanOccupancyPct=82.9  gap=+22.9
        //
        // Entertainment runs above break-even and clears. Recreation averages
        // 19% of its visitor capacity filled against the 75% vanilla asks of
        // it, so its service accumulates however many customers arrive: the
        // day and night cycle caps the average far below the requirement, and
        // no arrival rate reaches it. Lowering m_BreakEvenOccupancy to close
        // that gap was tried and removed in the same session. 0.60 (1.25x
        // spend per visitor) left the gap at -40 and cost about 25% against
        // the build without it, reaching 30 icons in 42.9 minutes where the
        // unmodified seek levers took 33.7. Closing a 19-against-75 gap needs
        // roughly 0.19, a 4x multiplier, which would strip the stock from
        // every healthy venue in the city. It is a vanilla balance problem,
        // not something this mod can reach; these counters are kept so the
        // gap can be read directly instead of averaged by hand.
        //
        // Rolling 24 hour occupancy, per resource and venue kind. A venue has
        // to average m_BreakEvenOccupancy of its visitor capacity filled
        // across a whole day before its visitors consume what its workforce
        // produces, so a single evening sample says nothing: peak occupancy
        // and the figure it would have to beat are not comparable. These are.
        // Capacity weighted rather than a mean of hourly percentages, because
        // capacity moves during a run as buildings level up and shops come
        // and go.
        private const int kOccupancyCells = 24;
        private readonly long[] m_OccupancyPresentByHour =
            new long[EconomyUtils.ResourceCount * 3 * kOccupancyCells];
        private readonly long[] m_OccupancyCapacityByHour =
            new long[EconomyUtils.ResourceCount * 3 * kOccupancyCells];
        private readonly bool[] m_OccupancyHourSampled =
            new bool[EconomyUtils.ResourceCount * 3 * kOccupancyCells];

        private void RecordVenueOccupancy(int slot, int hour, int capacity, int present)
        {
            int cell = (slot * kOccupancyCells) + hour;
            m_OccupancyPresentByHour[cell] = present;
            m_OccupancyCapacityByHour[cell] = capacity;
            m_OccupancyHourSampled[cell] = true;
        }

        // Hours is the authority on whether the mean is usable; the mean and
        // the gap both report -1 when no hour of this group has been sampled,
        // and the gap is legitimately negative whenever a group sits below
        // the occupancy it needs to break even.
        private void SummarizeVenueOccupancy(int slot, out int hours, out double meanPct)
        {
            hours = 0;
            meanPct = -1.0;
            long present = 0;
            long capacity = 0;
            for (int hour = 0; hour < 24; hour++)
            {
                int cell = (slot * kOccupancyCells) + hour;
                if (!m_OccupancyHourSampled[cell])
                {
                    continue;
                }
                hours++;
                present += m_OccupancyPresentByHour[cell];
                capacity += m_OccupancyCapacityByHour[cell];
            }
            if (capacity > 0)
            {
                meanPct = 100.0 * present / capacity;
            }
        }

        private void CreateTouristDiagnosticQuery()
        {
            m_SeekingTouristQuery = GetEntityQuery(
                ComponentType.ReadOnly<TouristHousehold>(),
                ComponentType.ReadOnly<LodgingSeeker>(),
                ComponentType.Exclude<Game.Agents.MovingAway>(),
                ComponentType.Exclude<Game.Common.Deleted>(),
                ComponentType.Exclude<Game.Tools.Temp>());
            m_LeisureDistrictQuery = GetEntityQuery(
                ComponentType.ReadOnly<LeisureDistrict>(),
                ComponentType.Exclude<Game.Common.Deleted>(),
                ComponentType.Exclude<Game.Tools.Temp>());
        }

        private bool IsTargetDiagnosticHourDue()
        {
            return ((int)(m_TargetTimeSystem.normalizedTime * 24f)) % 24 !=
                m_LastTargetDiagnosticHour ||
                Mod.DiagnosticReportGeneration != m_LastReportGeneration;
        }

        private void ResetTargetDiagnostics()
        {
            m_LastTargetDiagnosticHour = -1;
            m_LastReportGeneration = Mod.DiagnosticReportGeneration;
            m_RecordTargetDiagnostics = false;
            m_RecordOnDemandReport = false;
            m_TargetEntertainmentLogged = 0;
            m_TargetRecreationLogged = 0;
            m_TargetMealsLogged = 0;
            m_TargetLodgingLogged = 0;
            m_TargetOtherLogged = 0;
            m_HasDiagnosticConfig = false;
            System.Array.Clear(
                m_OccupancyHourSampled, 0, m_OccupancyHourSampled.Length);
            ResetSeekDiagnostics();
        }

        private void BeginTargetDiagnostics()
        {
            m_TargetDiagnosticHour =
                ((int)(m_TargetTimeSystem.normalizedTime * 24f)) % 24;
            int reportGeneration = Mod.DiagnosticReportGeneration;
            m_RecordOnDemandReport = reportGeneration != m_LastReportGeneration;
            m_RecordTargetDiagnostics =
                m_TargetDiagnosticHour != m_LastTargetDiagnosticHour ||
                m_RecordOnDemandReport;

            if (!m_RecordTargetDiagnostics)
            {
                return;
            }

            m_LastTargetDiagnosticHour = m_TargetDiagnosticHour;
            m_LastReportGeneration = reportGeneration;
            if (m_RecordOnDemandReport)
            {
                LogUtils.Info($"[NCF-REPORT-LEISURE] requested={reportGeneration} hour={m_TargetDiagnosticHour:D2} build={Mod.PerfBuildIdentity}");
            }
            m_TargetEntertainmentLogged = 0;
            m_TargetRecreationLogged = 0;
            m_TargetMealsLogged = 0;
            m_TargetLodgingLogged = 0;
            m_TargetOtherLogged = 0;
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
            m_DiagnosticNoCustomersLimit =
                SystemAPI.TryGetSingleton<CompanyNotificationParameterData>(out var notificationConfig)
                    ? notificationConfig.m_NoCustomersServiceLimit : -1f;

            // Use vanilla's 1.7 helpers and the same read-only lookup contexts.
            EntityManager.CompleteDependencyBeforeRO<LocationVisitor>();
            EntityManager.CompleteDependencyBeforeRO<RideVisitors>();
            EntityManager.CompleteDependencyBeforeRO<InstalledUpgrade>();
            EntityManager.CompleteDependencyBeforeRO<PropertyRenter>();
            EntityManager.CompleteDependencyBeforeRO<PrefabRef>();
            EntityManager.CompleteDependencyBeforeRO<Game.Companies.WorkProvider>();
            EntityManager.CompleteDependencyBeforeRO<CompanyStatisticData>();
            m_DiagnosticStatistics = SystemAPI.GetComponentLookup<CompanyStatisticData>(true);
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

        private string DescribeConsumption(Entity company, Resource resource, int service, int maxService)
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
            // Optimistic clearance workload with NO new service production.
            // Visitor-hours are summed across visitors, not wall-clock time.
            double visitorHours = validUse && maxService > 0 && m_DiagnosticNoCustomersLimit >= 0f
                ? 24.0 * math.max(0, service - (int)math.floor(maxService * m_DiagnosticNoCustomersLimit)) / usePerDay
                : -1;
            return $" consumptionStatus={status} capacity={capacity} present={present} " +
                $"serviceUsePerVisitorDay={usePerDay:F2} breakEvenOccupancy={m_DiagnosticLeisureConfig.m_BreakEvenOccupancy:F3} " +
                $"visitorHoursToClearNoProduction={visitorHours:F2}";
        }

        private void LogTargetWarning(
            Resource resource,
            Entity company,
            Entity iconTarget,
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

            int limit = m_RecordOnDemandReport
                ? kMaxRequestedWarningsPerResource : kMaxTargetWarningsPerResource;

            if (resource == Resource.Entertainment)
            {
                if (m_TargetEntertainmentLogged++ >= limit)
                {
                    return;
                }
            }
            else if (resource == Resource.Recreation)
            {
                if (m_TargetRecreationLogged++ >= limit)
                {
                    return;
                }
            }
            else if (resource == Resource.Meals)
            {
                if (m_TargetMealsLogged++ >= limit)
                {
                    return;
                }
            }
            else if (resource == Resource.Lodging)
            {
                if (m_TargetLodgingLogged++ >= limit)
                {
                    return;
                }
            }
            else
            {
                if (m_TargetOtherLogged++ >= limit) return;
            }

            float unused = maxService > 0
                ? 100f * serviceAvailable / maxService
                : 0f;
            float price = maxService > 0
                ? EconomyUtils.GetServicePriceMultiplier(serviceAvailable, maxService)
                : -1f;
            Entity property = Entity.Null;
            int residentialProperties = -1;
            if (m_HasDiagnosticConfig &&
                m_DiagnosticLocations.m_PropertyRenters.TryGetComponent(company, out var renter))
            {
                property = renter.m_Property;
                if (m_DiagnosticLocations.m_PrefabRefs.TryGetComponent(property, out var propertyPrefab) &&
                    m_DiagnosticLocations.m_BuildingPropertyDatas.TryGetComponent(propertyPrefab.m_Prefab, out var propertyData))
                {
                    residentialProperties = propertyData.m_ResidentialProperties;
                }
            }

            string customerDetails = m_HasDiagnosticConfig &&
                m_DiagnosticStatistics.TryGetComponent(company, out var stats)
                ? $" currentCustomerCounter={stats.m_CurrentNumberOfCustomers}" +
                    $" monthlyCustomerCounter={stats.m_MonthlyCustomerCount}" +
                    $" incomeSnapshot={stats.m_Income} profitSnapshot={stats.m_Profit}"
                : " currentCustomerCounter=unavailable";
            int workerTarget = m_HasDiagnosticConfig &&
                m_DiagnosticServiceUse.m_WorkProviders.TryGetComponent(company, out var workforce)
                    ? workforce.m_MaxWorkers : -1;
            EntityManager.CompleteDependencyBeforeRO<Employee>();
            int employeeCount = EntityManager.HasBuffer<Employee>(company)
                ? EntityManager.GetBuffer<Employee>(company, true).Length : -1;
            bool signature = m_HasDiagnosticConfig && property != Entity.Null &&
                m_DiagnosticLocations.m_PrefabRefs.TryGetComponent(property, out var buildingPrefab) &&
                EntityManager.HasComponent<SignatureBuildingData>(buildingPrefab.m_Prefab);
            bool construction = property != Entity.Null &&
                EntityManager.HasComponent<Game.Objects.UnderConstruction>(property);

            string roomDetails = resource == Resource.Lodging
                ? $" freeRooms={freeRooms} occupiedHouseholds={occupiedRooms} totalRooms={freeRooms + occupiedRooms}"
                : DescribeConsumption(company, resource, serviceAvailable, maxService);

            LogUtils.Info(
                "[NCF-NEC-TARGET] " +
                $"{Mod.BenchmarkModeDescription} " +
                $"hour={m_TargetDiagnosticHour:D2} resource={resource} " +
                $"report={(m_RecordOnDemandReport ? m_LastReportGeneration : 0)} " +
                $"property={property.Index}:{property.Version} " +
                $"iconTarget={iconTarget.Index}:{iconTarget.Version} " +
                $"company={company.Index}:{company.Version} " +
                $"residentialProperties={residentialProperties} mixedUse={(residentialProperties > 0)} " +
                $"signature={signature} underConstruction={construction} workerTarget={workerTarget} employees={employeeCount} " +
                $"unused={unused:F1}% service={serviceAvailable} maxService={maxService} " +
                $"necServiceLimit={m_DiagnosticNoCustomersLimit:F3} priceMultiplier={price:F3} stock={stock}" +
                customerDetails + roomDetails);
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

            int limit = m_RecordOnDemandReport
                ? kMaxRequestedWarningsPerResource : kMaxTargetWarningsPerResource;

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
                $"leisureServiceSum={pressure.ServiceSum} " +
                $"leisureMaxServiceSum={pressure.MaxServiceSum} " +
                $"meanUnused={(pressure.MaxServiceSum > 0 ? 100d * pressure.ServiceSum / pressure.MaxServiceSum : -1d):F1}% " +
                $"report={(m_RecordOnDemandReport ? m_LastReportGeneration : 0)} " +
                $"loggedEnt={System.Math.Min(m_TargetEntertainmentLogged, limit)} " +
                $"loggedRec={System.Math.Min(m_TargetRecreationLogged, limit)} " +
                $"loggedMeals={System.Math.Min(m_TargetMealsLogged, limit)} " +
                $"loggedLodging={System.Math.Min(m_TargetLodgingLogged, limit)}");

            LogTourismSnapshot();
            LogLeisureTargets();
            LogVenueMix();
            LogSeekDiagnostics(desiredFactor);
            m_RecordTargetDiagnostics = false;
            m_RecordOnDemandReport = false;
        }

        private void LogLeisureTargets()
        {
            // Hourly current assignments, not a trip or visitor rate.
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            int[] targets = new int[(int)LeisureType.Count];
            int seeking = 0;
            int unresolved = 0;
            int assigned = 0;
            EntityManager.CompleteDependencyBeforeRO<PrefabRef>();
            EntityManager.CompleteDependencyBeforeRO<LeisureProviderData>();
            ComponentLookup<PrefabRef> prefabs = SystemAPI.GetComponentLookup<PrefabRef>(true);
            ComponentLookup<LeisureProviderData> providers =
                SystemAPI.GetComponentLookup<LeisureProviderData>(true);
            foreach (RefRO<Leisure> leisure in
                SystemAPI.Query<RefRO<Leisure>>()
                    .WithAll<Citizen>()
                    .WithNone<Game.Common.Deleted, Game.Tools.Temp>())
            {
                Entity target = leisure.ValueRO.m_TargetAgent;
                if (target == Entity.Null)
                {
                    seeking++;
                }
                else if (prefabs.TryGetComponent(target, out var prefab) &&
                    providers.TryGetComponent(prefab.m_Prefab, out var provider) &&
                    (uint)provider.m_LeisureType < (uint)LeisureType.Count)
                {
                    targets[(int)provider.m_LeisureType]++;
                    assigned++;
                }
                else
                {
                    unresolved++;
                }
            }

            int report = m_RecordOnDemandReport ? m_LastReportGeneration : 0;
            int leisureDistricts = m_LeisureDistrictQuery.CalculateEntityCount();
            double elapsedMs = (System.Diagnostics.Stopwatch.GetTimestamp() - started) *
                1000.0 / System.Diagnostics.Stopwatch.Frequency;
            LogUtils.Info($"[NCF-LEISURE-TARGETS] hour={m_TargetDiagnosticHour:D2} report={report} " +
                $"seeking={seeking} assigned={assigned} unresolved={unresolved} " +
                $"leisureDistricts={leisureDistricts} sampleOnly=true " +
                $"scanMs={elapsedMs:F2}");
            for (int i = 0; i < targets.Length; i++)
            {
                if (targets[i] > 0)
                {
                    LogUtils.Info($"[NCF-LEISURE-TYPE] hour={m_TargetDiagnosticHour:D2} report={report} " +
                        $"type={(LeisureType)i} assigned={targets[i]}");
                }
            }

            if (m_HasDiagnosticConfig)
            {
                LogUtils.Info($"[NCF-LEISURE-CONFIG] hour={m_TargetDiagnosticHour:D2} report={report} " +
                    $"wellbeingThreshold={m_DiagnosticLeisureConfig.m_LeisureWellbeingThreshold} " +
                    $"counterSeekThreshold={m_DiagnosticLeisureConfig.m_LeisureCounterSeekThreshold} " +
                    $"visitDuration={m_DiagnosticLeisureConfig.m_VisitDuration:F1} " +
                    $"roundTripTolerance={m_DiagnosticLeisureConfig.m_RoundTripTimeTolerance:F3} " +
                    $"breakEvenOccupancy={m_DiagnosticLeisureConfig.m_BreakEvenOccupancy:F3} " +
                    $"districtChance={m_DiagnosticLeisureConfig.m_LeisureDistrictChance:F3} " +
                    $"mealsWeight={m_DiagnosticLeisureConfig.GetDistrictLeisureTypeMultiplier(LeisureType.Meals):F3} " +
                    $"entertainmentWeight={m_DiagnosticLeisureConfig.GetDistrictLeisureTypeMultiplier(LeisureType.Entertainment):F3} " +
                    $"commercialWeight={m_DiagnosticLeisureConfig.GetDistrictLeisureTypeMultiplier(LeisureType.Commercial):F3} " +
                    $"cityParkWeight={m_DiagnosticLeisureConfig.GetDistrictLeisureTypeMultiplier(LeisureType.CityPark):F3} " +
                    $"cityPark2Weight={m_DiagnosticLeisureConfig.GetDistrictLeisureTypeMultiplier(LeisureType.CityPark2):F3} " +
                    $"zooWeight={m_DiagnosticLeisureConfig.GetDistrictLeisureTypeMultiplier(LeisureType.Zoo):F3} " +
                    $"natureWeight={m_DiagnosticLeisureConfig.GetDistrictLeisureTypeMultiplier(LeisureType.NatureReserve):F3} " +
                    $"amusementWeight={m_DiagnosticLeisureConfig.GetDistrictLeisureTypeMultiplier(LeisureType.AmusementPark):F3}");
            }
        }

        private void LogVenueMix()
        {
            if (!m_HasDiagnosticConfig)
            {
                return;
            }

            // All commercial resources: mixed retail needs its own denominator.
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            VenueMix[] mix = new VenueMix[EconomyUtils.ResourceCount * 3];
            Resource[] resources = new Resource[EconomyUtils.ResourceCount];
            EntityManager.CompleteDependencyBeforeRO<Employee>();
            EntityManager.CompleteDependencyBeforeRO<SignatureBuildingData>();
            var employees = SystemAPI.GetBufferLookup<Employee>(true);
            var signatures = SystemAPI.GetComponentLookup<SignatureBuildingData>(true);
            ComponentLookup<ServiceCompanyData> serviceData =
                SystemAPI.GetComponentLookup<ServiceCompanyData>(true);
            foreach ((
                RefRO<ServiceAvailable> service,
                RefRO<CompanyNotifications> notification,
                RefRO<PrefabRef> prefab,
                Entity company) in
                SystemAPI.Query<RefRO<ServiceAvailable>, RefRO<CompanyNotifications>, RefRO<PrefabRef>>()
                    .WithAll<CommercialCompany>()
                    .WithNone<Game.Common.Deleted, Game.Tools.Temp>()
                    .WithEntityAccess())
            {
                Entity companyPrefab = prefab.ValueRO.m_Prefab;
                if (!m_DiagnosticServiceUse.m_ProcessDatas.TryGetComponent(companyPrefab, out var process))
                {
                    continue;
                }

                Resource resource = process.m_Output.m_Resource;
                int resourceIndex = EconomyUtils.GetResourceIndex(resource);
                if (resource == Resource.NoResource || resourceIndex < 0 || resourceIndex >= resources.Length)
                {
                    continue;
                }
                resources[resourceIndex] = resource;

                Entity property = Entity.Null;
                int propertyKind = 2;
                bool signature = false;
                if (m_DiagnosticLocations.m_PropertyRenters.TryGetComponent(company, out var renter))
                {
                    property = renter.m_Property;
                    if (m_DiagnosticLocations.m_PrefabRefs.TryGetComponent(property, out var propertyPrefab) &&
                        m_DiagnosticLocations.m_BuildingPropertyDatas.TryGetComponent(propertyPrefab.m_Prefab, out var propertyData))
                    {
                        propertyKind = PropertyUtils.IsMixedBuilding(propertyData) ? 0 : 1;
                        signature = signatures.HasComponent(propertyPrefab.m_Prefab);
                    }
                }

                ref VenueMix group = ref mix[resourceIndex * 3 + propertyKind];
                group.Shops++;
                bool warned = notification.ValueRO.m_NoCustomersEntity != Entity.Null;
                if (warned)
                {
                    group.Warnings++;
                }
                if (signature)
                {
                    group.SignatureShops++;
                    if (warned) group.SignatureWarnings++;
                }
                if (m_DiagnosticServiceUse.m_WorkProviders.TryGetComponent(company, out var workforce))
                {
                    group.StaffingKnown++;
                    group.WorkerTargets += workforce.m_MaxWorkers;
                }
                if (employees.TryGetBuffer(company, out var employeeBuffer))
                    group.Employees += employeeBuffer.Length;
                if (serviceData.TryGetComponent(companyPrefab, out var servicePrefab) &&
                    servicePrefab.m_MaxService > 0)
                {
                    group.PricedShops++;
                    group.PriceMultiplierSum += EconomyUtils.GetServicePriceMultiplier(
                        service.ValueRO.m_ServiceAvailable, servicePrefab.m_MaxService);
                    group.UnusedServiceSum += 100.0 * service.ValueRO.m_ServiceAvailable /
                        servicePrefab.m_MaxService;
                }

                Entity location = LeisureUtils.GetVisitLocation(company, ref m_DiagnosticLocations.m_PropertyRenters);
                if (LeisureUtils.TryGetProviderCapacity(company, companyPrefab, location,
                    ref m_DiagnosticLocations, out int capacity))
                {
                    group.CapacityKnown++;
                    group.TotalCapacity += capacity;
                    if (warned)
                    {
                        group.WarnedCapacity += capacity;
                    }
                    if (signature)
                    {
                        group.SignatureCapacity += capacity;
                    }
                }
                if (m_DiagnosticLocations.m_LocationVisitors.TryGetBuffer(location, out var visitors))
                {
                    int present = LeisureUtils.CountPresent(location, visitors,
                        ref m_DiagnosticLocations.m_RideVisitors);
                    group.VisitorCountKnown++;
                    group.PresentVisitors += present;
                    if (warned)
                    {
                        group.WarnedPresent += present;
                    }
                    if (signature)
                    {
                        group.SignaturePresent += present;
                    }
                    if (warned && present == 0)
                    {
                        group.WarningZeroVisitors++;
                    }
                }
            }

            string[] kinds = { "mixed", "standalone", "unknown" };
            int report = m_RecordOnDemandReport ? m_LastReportGeneration : 0;
            double elapsedMs = (System.Diagnostics.Stopwatch.GetTimestamp() - started) *
                1000.0 / System.Diagnostics.Stopwatch.Frequency;
            for (int resourceIndex = 0; resourceIndex < resources.Length; resourceIndex++)
            {
                for (int kind = 0; kind < kinds.Length; kind++)
                {
                    int slot = (resourceIndex * 3) + kind;
                    VenueMix group = mix[slot];
                    if (group.Shops == 0)
                    {
                        continue;
                    }

                    // Retail rows report no visitor capacity, so they get no
                    // sample and no mean rather than a division by zero.
                    if (group.CapacityKnown > 0 && group.TotalCapacity > 0)
                    {
                        RecordVenueOccupancy(
                            slot, m_TargetDiagnosticHour,
                            group.TotalCapacity, group.PresentVisitors);
                    }
                    SummarizeVenueOccupancy(slot, out int occupancyHours, out double meanOccupancyPct);
                    double breakEvenPct =
                        100.0 * m_DiagnosticLeisureConfig.m_BreakEvenOccupancy;

                    // aimIndex is the share of this group's occupied slots
                    // that sit in warned venues, divided by the share of its
                    // capacity those venues hold. Above 1.0 means trips are
                    // landing on the venues with a backlog more often than
                    // seat count alone would give; at 1.0 the destination
                    // bias is doing nothing and arrivals are merely
                    // proportional to size.
                    double warnedCapacityShare = group.TotalCapacity > 0
                        ? (double)group.WarnedCapacity / group.TotalCapacity : -1.0;
                    double warnedPresentShare = group.PresentVisitors > 0
                        ? (double)group.WarnedPresent / group.PresentVisitors : -1.0;
                    double aimIndex = warnedCapacityShare > 0 && warnedPresentShare >= 0
                        ? warnedPresentShare / warnedCapacityShare : -1.0;
                    LogUtils.Info($"[NCF-VENUE-MIX] hour={m_TargetDiagnosticHour:D2} report={report} " +
                        $"resource={resources[resourceIndex]} kind={kinds[kind]} shops={group.Shops} " +
                        $"warnings={group.Warnings} capacityKnown={group.CapacityKnown} " +
                        $"signatureShops={group.SignatureShops} signatureWarnings={group.SignatureWarnings} " +
                        $"staffingKnown={group.StaffingKnown} workerTargets={group.WorkerTargets} employees={group.Employees} " +
                        $"totalCapacity={group.TotalCapacity} visitorCountKnown={group.VisitorCountKnown} " +
                        $"presentVisitors={group.PresentVisitors} warningZeroVisitors={group.WarningZeroVisitors} " +
                        $"pricedShops={group.PricedShops} " +
                        $"meanPriceMultiplier={(group.PricedShops > 0 ? group.PriceMultiplierSum / group.PricedShops : -1):F3} " +
                        $"meanUnusedServicePct={(group.PricedShops > 0 ? group.UnusedServiceSum / group.PricedShops : -1):F1} " +
                        $"occupancyHours={occupancyHours} " +
                        $"meanOccupancyPct={meanOccupancyPct:F1} " +
                        $"breakEvenPct={breakEvenPct:F1} " +
                        $"occupancyGapPct={(meanOccupancyPct >= 0 ? meanOccupancyPct - breakEvenPct : -1):F1} " +
                        $"warnedCapacity={group.WarnedCapacity} " +
                        $"warnedPresent={group.WarnedPresent} " +
                        $"aimIndex={aimIndex:F2} " +
                        $"signatureCapacity={group.SignatureCapacity} " +
                        $"signaturePresent={group.SignaturePresent} " +
                        $"signatureCapacityPct={(group.TotalCapacity > 0 ? 100.0 * group.SignatureCapacity / group.TotalCapacity : -1):F1} " +
                        $"signatureVisitorPct={(group.PresentVisitors > 0 ? 100.0 * group.SignaturePresent / group.PresentVisitors : -1):F1} " +
                        $"signatureShopPct={(group.Shops > 0 ? 100.0 * group.SignatureShops / group.Shops : -1):F1} " +
                        $"scanMs={elapsedMs:F2}");
                }
            }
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
