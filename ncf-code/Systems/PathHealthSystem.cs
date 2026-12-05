// <copyright file="PathHealthSystem.cs" company="River-Mochi">
// Copyright (c) 2026 River-Mochi. All rights reserved.
// Licensed under the GNU General Public License v3.0 or later,
// with the Cities: Skylines II Linking Exception.
// See LICENSE and LICENSE-EXCEPTION in the project root.
// This notice MUST be kept with copies or substantial portions of this code.
// ================= </copyright> ======================

// Sampled search and travel states, not event totals or success/failure rates.
#if DEBUG || NCF_PERF_TEST
using CS2Shared.RiverMochi;
using Game;
using Game.Citizens;
using Game.Companies;
using Game.Economy;
using Game.Pathfind;
using Game.Prefabs;
using Game.Simulation;
using Unity.Entities;

namespace NoCustomersFix.Systems
{
    public partial class PathHealthSystem : GameSystemBase
    {
        private TimeSystem m_TimeSystem = null!;
        private ResourceSystem m_ResourceSystem = null!;
        private EntityQuery m_QueuedBuyerQuery;

        private struct PathCounts
        {
            public int Total;
            public int Pending;
            public int Failed;
            public int Stuck;
            public int NegativeCost;

            public void Add(PathInformation path)
            {
                Total++;
                bool pending = (path.m_State & PathFlags.Pending) != 0;
                if (pending) Pending++;
                if ((path.m_State & PathFlags.Failed) != 0) Failed++;
                if ((path.m_State & PathFlags.Stuck) != 0) Stuck++;
                // An unfinished request does not yet have a result to diagnose.
                if (!pending && path.m_TotalCost < 0f) NegativeCost++;
            }

            public string Describe(string name)
            {
                return $"{name}={Total} {name}Pending={Pending} " +
                    $"{name}Failed={Failed} {name}Stuck={Stuck} " +
                    $"{name}CompletedNegativeCost={NegativeCost}";
            }
        }

        public override int GetUpdateInterval(SystemUpdatePhase phase) => 4096;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_TimeSystem = World.GetOrCreateSystemManaged<TimeSystem>();
            m_ResourceSystem = World.GetOrCreateSystemManaged<ResourceSystem>();
            m_QueuedBuyerQuery = GetEntityQuery(
                ComponentType.ReadOnly<Citizen>(),
                ComponentType.ReadOnly<ResourceBuyer>(),
                ComponentType.Exclude<PathInformation>(),
                ComponentType.Exclude<Game.Common.Deleted>(),
                ComponentType.Exclude<Game.Tools.Temp>());
        }

        protected override void OnUpdate()
        {
            // Main-thread lookup reads must wait for vanilla's writers.
            EntityManager.CompleteDependencyBeforeRO<ResourceBuyer>();
            EntityManager.CompleteDependencyBeforeRO<OnlineShopping>();
            EntityManager.CompleteDependencyBeforeRO<TravelPurpose>();
            EntityManager.CompleteDependencyBeforeRO<Leisure>();
            EntityManager.CompleteDependencyBeforeRO<ResourceData>();
            ComponentLookup<ResourceBuyer> buyers = SystemAPI.GetComponentLookup<ResourceBuyer>(true);
            ComponentLookup<OnlineShopping> online = SystemAPI.GetComponentLookup<OnlineShopping>(true);
            ComponentLookup<ResourceData> resourceData = SystemAPI.GetComponentLookup<ResourceData>(true);
            ComponentLookup<TravelPurpose> purposes = SystemAPI.GetComponentLookup<TravelPurpose>(true);
            ComponentLookup<Leisure> leisure = SystemAPI.GetComponentLookup<Leisure>(true);
            PathCounts inPersonSearch = default;
            PathCounts onlineSearch = default;
            PathCounts virtualSearch = default;
            PathCounts unknownSearch = default;
            PathCounts shoppingTravel = default;
            PathCounts leisurePath = default;

            // ResourceBuyer owns the request after HouseholdNeed has been cleared.
            // Restrict this scan to citizens, rather than all city paths.
            foreach ((RefRO<PathInformation> pathRef, Entity entity) in
                SystemAPI.Query<RefRO<PathInformation>>().WithAll<Citizen>()
                    .WithNone<Game.Common.Deleted, Game.Tools.Temp>().WithEntityAccess())
            {
                PathInformation path = pathRef.ValueRO;
                if (buyers.HasComponent(entity))
                {
                    Resource resource = buyers[entity].m_ResourceNeeded;
                    Entity prefab = resource == Resource.NoResource
                        ? Entity.Null : m_ResourceSystem.GetPrefab(resource);
                    if (prefab == Entity.Null || !resourceData.HasComponent(prefab))
                    {
                        unknownSearch.Add(path);
                    }
                    else if (resourceData[prefab].m_Weight == 0f)
                    {
                        virtualSearch.Add(path);
                    }
                    else if (online.HasComponent(entity))
                    {
                        onlineSearch.Add(path);
                    }
                    else
                    {
                        inPersonSearch.Add(path);
                    }
                }
                else if (purposes.HasComponent(entity) &&
                    purposes[entity].m_Purpose == Game.Citizens.Purpose.Shopping)
                {
                    shoppingTravel.Add(path);
                }

                if (leisure.HasComponent(entity))
                {
                    leisurePath.Add(path);
                }
            }

            // Queued buyers have not yet chosen online versus in-person shopping.
            int queuedBuyers = m_QueuedBuyerQuery.CalculateEntityCount();
            int minute = (int)(m_TimeSystem.normalizedTime * 1440f);
            LogUtils.Info(
                "[NCF-PATH] sampleOnly=true " +
#if NCF_PERF_TEST
                Mod.BenchmarkModeDescription + " " +
#endif
                $"cityTime={minute / 60:D2}:{minute % 60:D2} queuedBuyers={queuedBuyers} " +
                inPersonSearch.Describe("inPersonSearch") + " " +
                onlineSearch.Describe("onlineSearch") + " " +
                virtualSearch.Describe("virtualSearch") + " " +
                unknownSearch.Describe("unknownSearch") + " " +
                shoppingTravel.Describe("shoppingTravel") + " " +
                leisurePath.Describe("leisurePath"));
        }
    }
}
#endif
