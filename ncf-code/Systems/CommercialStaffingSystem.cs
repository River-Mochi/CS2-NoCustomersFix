// <copyright file="CommercialStaffingSystem.cs" company="River-Mochi">
// Copyright (c) 2026 River-Mochi. All rights reserved.
// Licensed under the GNU General Public License v3.0 or later,
// with the Cities: Skylines II Linking Exception.
// See LICENSE and LICENSE-EXCEPTION in the project root.
// This notice MUST be kept with copies or substantial portions of this code.
// ================= </copyright> ======================

using CS2Shared.RiverMochi;
using Game;
using Game.Buildings;
using Game.Companies;
using Game.Economy;
using Game.Prefabs;
using Game.Simulation;
using Unity.Entities;
using Unity.Mathematics;

namespace NoCustomersFix.Systems
{
    // Runs after vanilla's own staffing decision, on the same company slice.
    // Changes hiring targets, never employee buffers or citizen Worker data.
    public partial class CommercialStaffingSystem : GameSystemBase
    {
        private SimulationSystem m_Simulation = null!;

        public override int GetUpdateInterval(SystemUpdatePhase phase) =>
            262144 / (CommercialAISystem.kUpdatesPerDay * 16);

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Simulation = World.GetOrCreateSystemManaged<SimulationSystem>();
            RequireForUpdate<EconomyParameterData>();
        }

        protected override void OnUpdate()
        {
#if NCF_PERF_TEST
            if (!Mod.ProductionReliefEnabled) return;
#endif
            if (!SystemAPI.TryGetSingleton<EconomyParameterData>(out var economy)) return;
            float share = economy.m_MixedBuildingCompanyRentPercentage;
            // Unsupported/overridden values must not become mass job cuts.
            if (!math.isfinite(share) || share <= 0f || share >= 1f) return;

            EntityManager.CompleteDependencyBeforeRO<PrefabRef>();
            EntityManager.CompleteDependencyBeforeRO<BuildingData>();
            EntityManager.CompleteDependencyBeforeRO<BuildingPropertyData>();
            EntityManager.CompleteDependencyBeforeRO<SpawnableBuildingData>();
            EntityManager.CompleteDependencyBeforeRO<ServiceCompanyData>();
            EntityManager.CompleteDependencyBeforeRO<IndustrialProcessData>();
            EntityManager.CompleteDependencyBeforeRO<Resources>();
            EntityManager.CompleteDependencyBeforeRO<CompanyNotifications>();
            var prefabs = SystemAPI.GetComponentLookup<PrefabRef>(true);
            var buildings = SystemAPI.GetComponentLookup<BuildingData>(true);
            var properties = SystemAPI.GetComponentLookup<BuildingPropertyData>(true);
            var spawnables = SystemAPI.GetComponentLookup<SpawnableBuildingData>(true);
            var services = SystemAPI.GetComponentLookup<ServiceCompanyData>(true);
            var processes = SystemAPI.GetComponentLookup<IndustrialProcessData>(true);
            var resources = SystemAPI.GetBufferLookup<Resources>(true);
            var notifications = SystemAPI.GetComponentLookup<CompanyNotifications>(true);
            uint slice = SimulationUtils.GetUpdateFrame(m_Simulation.frameIndex,
                CommercialAISystem.kUpdatesPerDay, 16);
            float hour = World.GetExistingSystemManaged<TimeSystem>().normalizedTime * 24f;

            foreach ((RefRW<WorkProvider> workforce, RefRO<ServiceAvailable> service,
                RefRO<PrefabRef> prefab, RefRO<PropertyRenter> renter, Entity company) in
                SystemAPI.Query<RefRW<WorkProvider>, RefRO<ServiceAvailable>, RefRO<PrefabRef>, RefRO<PropertyRenter>>()
                    .WithAll<CommercialCompany>()
                    .WithSharedComponentFilter(new UpdateFrame(slice))
                    .WithNone<Game.Common.Created, Game.Common.Deleted, Game.Tools.Temp>()
                    .WithEntityAccess())
            {
                if (!services.TryGetComponent(prefab.ValueRO.m_Prefab, out var serviceData) ||
                    serviceData.m_MaxService <= 0 ||
                    !processes.TryGetComponent(prefab.ValueRO.m_Prefab, out var process) ||
                    process.m_Output.m_Resource == Resource.NoResource ||
                    process.m_Output.m_Resource == Resource.Lodging ||
                    EconomyUtils.IsOfficeResource(process.m_Output.m_Resource) ||
                    !resources.TryGetBuffer(company, out var stock) ||
                    EconomyUtils.GetResources(process.m_Output.m_Resource, stock) <= 200)
                    continue;

                float unused = (float)service.ValueRO.m_ServiceAvailable / serviceData.m_MaxService;
                if (unused < 0.80f) continue;
                Entity property = renter.ValueRO.m_Property;
                if (!prefabs.TryGetComponent(property, out var propertyPrefab) ||
                    !buildings.TryGetComponent(propertyPrefab.m_Prefab, out var building) ||
                    !properties.TryGetComponent(propertyPrefab.m_Prefab, out var propertyData) ||
                    !spawnables.TryGetComponent(propertyPrefab.m_Prefab, out var spawnable)) continue;

                int before = workforce.ValueRO.m_MaxWorkers;
                int desired = before;
                bool mixed = PropertyUtils.IsMixedBuilding(propertyData);
                int fullSize = CompanyUtils.GetCommercialMaxFittingWorkers(
                    building, propertyData, spawnable.m_Level, serviceData);
                int mixedLimit = math.max(CommercialAISystem.kMinimumEmployee,
                    (int)math.ceil(fullSize * share));
                if (mixed && fullSize > 0 && before > mixedLimit)
                {
                    desired = mixedLimit;
                }
                else if (hour >= 6f && hour < 22f && unused >= 0.84f && unused < 1f &&
                    notifications.TryGetComponent(company, out var notification) &&
                    notification.m_NoCustomersEntity != Entity.Null)
                {
                    // Daytime only: do not add downsizing for a night lull.
                    // Same one-job step and minimum as vanilla, but allow it
                    // where NCF stops production before the full-service gate.
                    // At 100% vanilla already handles this; never double it.
                    desired = math.max(CommercialAISystem.kMinimumEmployee, before - 1);
                    desired = math.min(before, desired);
                }
                if (desired == before) continue;
                workforce.ValueRW.m_MaxWorkers = desired;
#if DEBUG || NCF_PERF_TEST
                LogUtils.Info($"[NCF-STAFFING] frame={m_Simulation.frameIndex} " +
                    $"company={company.Index}:{company.Version} property={property.Index}:{property.Version} " +
                    $"resource={process.m_Output.m_Resource} mixedUse={mixed} " +
                    $"reason={(mixed && before > mixedLimit ? "mixedCapacity" : "blockedVanillaDownsize")} " +
                    $"target={before}->{desired} fullSizeLimit={fullSize} mixedLimit={mixedLimit} " +
                    $"commercialShare={share:F3} unused={unused:F3} layoffsHandledByVanilla=true");
#endif
            }
        }
    }
}
