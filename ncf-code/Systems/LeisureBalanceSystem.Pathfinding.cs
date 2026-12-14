// <copyright file="LeisureBalanceSystem.Pathfinding.cs" company="River-Mochi">
// Copyright (c) 2026 River-Mochi. All rights reserved.
// Licensed under the GNU General Public License v3.0 or later,
// with the Cities: Skylines II Linking Exception.
// See LICENSE and LICENSE-EXCEPTION in the project root.
// This notice MUST be kept with copies or substantial portions of this code.
// ================= </copyright> ======================

// File: Systems/LeisureBalanceSystem.Pathfinding.cs
// Purpose: Move real leisure customers toward overstocked commercial venues.

using CS2Shared.RiverMochi;

using Game.Areas;
using Game.Prefabs;

using Unity.Entities;
using Unity.Mathematics;

namespace NoCustomersFix.Systems
{
    public partial class LeisureBalanceSystem
    {
        // CitizenPathfindSetup assembles a leisure candidate's cost as
        // num2 + num * urgencyFactor, where num2 carries the store-fill,
        // capacity and reserved terms and num carries the wrong-type, random
        // and district terms. Only num is softened when a citizen is in a
        // hurry, so the store-fill term below always lands at full weight.
        //
        // m_StoreFillPenalty is added only for providers that own
        // ServiceAvailable and ServiceCompanyData, so it is the one leisure
        // cost term that no park, beach or attraction carries. It is applied
        // as lerp(y, x, serviceAvailable / maxService), so deepening x alone
        // pulls hardest on the most overstocked shops and fades out on its own
        // as their service drains. The hard occupancy cap and the
        // reserved-overflow penalty are untouched and still bound how many
        // citizens one venue can take, so the pull migrates to the next
        // struggling venue instead of piling onto one.
        private const float kMediumFullStoreBonus = 1500f;
        private const float kStrongFullStoreBonus = 3500f;

        // The empty-store end of the range is left at its baseline so a venue
        // that has sold its service back down looks exactly as vanilla left it.
        private const float kMaxFullStoreBonus = 4000f;

        // m_WrongLeisureTypePenalty is what locks a citizen to the activity
        // type they rolled. LeisureSystem.SelectLeisureType rolls
        // m_LeisureDistrictChance first and unconditionally: that share of
        // every citizen's leisure decision asks for CityPark2, Zoo,
        // NatureReserve or AmusementPark whether or not the city has a single
        // leisure district. With no district those seekers are wrong-type
        // against every provider in the city, so the penalty is pure dead
        // weight on them and on the cost budget their search is given.
        // With a district in the city the penalty is doing real steering work,
        // so it is only eased gently there.
        private const float kMediumWrongTypeScale = 0.80f;
        private const float kStrongWrongTypeScale = 0.55f;
        private const float kMediumWrongTypeScaleNoDistricts = 0.35f;
        private const float kStrongWrongTypeScaleNoDistricts = 0.12f;
        private const float kMinWrongTypePenalty = 250f;

        // m_BaseRandomMaxPenalty spreads candidates by +/- half its value.
        // - at the shipped 3000 the spread drowns out store fill
        // - narrowing it while shops struggle lets store fill decide
        // - 0.17 (the kMinRandomPenalty floor) was tested and reverted:
        //   no gain per game hour, not worth the convergence risk
        private const float kMediumRandomScale = 0.80f;
        private const float kStrongRandomScale = 0.50f;
        private const float kMinRandomPenalty = 500f;

        // m_CapacityPenalty is a function of occupancy share, not of free
        // slots. A company renting in a mixed-use building gets
        // m_MixedBuildingCompanyRentPercentage of the visitor capacity it
        // would have on its own (0.30 as shipped) while keeping full staff
        // and full m_MaxService, so it breaks even only at
        // m_BreakEvenOccupancy of a very small capacity. Two visitors in a
        // three-slot mixed venue already carry most of the penalty, while the
        // same two in a twenty-four-slot standalone venue carry none. Easing
        // the occupied end of the range lifts that handicap where it bites and
        // barely moves a large park, which sits near the empty end anyway.
        // m_CapacityHardCapMultiplier is left alone, so no venue takes more
        // visitors than vanilla allows.
        private const float kMediumCapacityScale = 0.70f;
        private const float kStrongCapacityScale = 0.40f;
        private const float kMinCapacityPenalty = 150f;

        // m_ReservedOverflowPenalty is the other occupancy curve, and measured
        // in city it is the one that actually decides small venues:
        // lerp(0, y, saturate(claimed - m_CapacityHardCapMultiplier)), where
        // claimed counts citizens already on their way.
        // - the hard cap ships at 1.00, not the 2.00 in the prefab source, so
        //   the ramp starts the moment commitments reach capacity
        // - traced candidates: it fired on ~13% of scored venues, averaging
        //   ~4300-4900 of its 8000 ceiling, while m_CapacityPenalty averaged
        //   3-27 over the same windows
        // - at that size it cancels the whole kStrongFullStoreBonus, so an
        //   empty small shop loses its bonus as soon as a few citizens commit
        // Scaling the ceiling keeps the shape and the deterrent, but stops it
        // from drowning out every other preference. The floor stays well above
        // the other penalties: over-committing must still cost more than
        // picking a worse venue type.
        private const float kMediumReservedScale = 0.70f;
        private const float kStrongReservedScale = 0.40f;
        private const float kMinReservedPenalty = 2000f;

        private EntityQuery m_LeisurePathfindParametersQuery;
        private EntityQuery m_LeisureDistrictPresenceQuery;
        private Entity m_PathfindParametersEntity = Entity.Null;
        private bool m_HasPathfindBaselines;
        private BiasedValue m_StoreFillBias;
        private BiasedValue m_WrongTypeBias;
        private BiasedValue m_RandomBias;
        private BiasedValue m_CapacityBias;
        private BiasedValue m_ReservedBias;
        private int m_LastLoggedStoreFillMode = -1;
        private int m_LastLoggedPathfindQueryCount = -1;

        // One tracked pathfind value: the value NCF found, the value NCF last
        // wrote, and whether another writer has taken it over. Every field
        // below is a single float, including m_StoreFillPenalty, where only
        // the full-store end ever moves.
        private struct BiasedValue
        {
            public float Baseline;
            public float LastApplied;
            public bool AppliedByUs;
            public bool YieldedToExternal;

            public void Capture(float current)
            {
                Baseline = current;
                LastApplied = current;
                AppliedByUs = false;
                YieldedToExternal = false;
            }

            // Do not repeatedly scale another mod's writes. Once a value NCF
            // did not write appears, that writer owns it until NCF is reset or
            // a city is loaded.
            public bool Observe(float current)
            {
                if (YieldedToExternal)
                {
                    return false;
                }

                // While NCF owns the value, judge it by what NCF wrote. A
                // reset back to Baseline is still somebody else's write, and
                // comparing against Baseline first would miss it.
                if (AppliedByUs ? current == LastApplied : current == Baseline)
                {
                    return false;
                }

                Baseline = current;
                LastApplied = current;
                AppliedByUs = false;
                YieldedToExternal = true;
                return true;
            }

            public bool TryApply(float current, float desired, out float value)
            {
                value = current;
                if (YieldedToExternal)
                {
                    return false;
                }

                LastApplied = desired;
                AppliedByUs = desired != Baseline;
                if (current == desired)
                {
                    return false;
                }

                value = desired;
                return true;
            }

            public bool TryRestore(float current, out float value)
            {
                value = current;
                bool owned = AppliedByUs && current == LastApplied;
                AppliedByUs = false;
                if (!owned)
                {
                    return false;
                }

                value = Baseline;
                return true;
            }
        }

        private void CreateDestinationBiasQueries()
        {
            m_LeisurePathfindParametersQuery =
                GetEntityQuery(
                    ComponentType.ReadWrite<LeisurePathfindParametersData>());

            // Leisure districts are where m_WrongLeisureTypePenalty is doing
            // real work. Without one, the district share of every leisure roll
            // can never be satisfied.
            m_LeisureDistrictPresenceQuery =
                GetEntityQuery(
                    ComponentType.ReadOnly<LeisureDistrict>(),
                    ComponentType.Exclude<Game.Common.Deleted>(),
                    ComponentType.Exclude<Game.Tools.Temp>());
        }

        private void ApplyDestinationBias(LeisurePressure pressure)
        {
            if (!Mod.LeisureDestinationBiasEnabled)
            {
                return;
            }

            if (m_StoreFillBias.YieldedToExternal &&
                m_WrongTypeBias.YieldedToExternal &&
                m_RandomBias.YieldedToExternal &&
                m_CapacityBias.YieldedToExternal &&
                m_ReservedBias.YieldedToExternal)
            {
                return;
            }

            int queryCount = m_LeisurePathfindParametersQuery.CalculateEntityCount();
            if (queryCount != 1)
            {
                if (queryCount != m_LastLoggedPathfindQueryCount)
                {
                    LogUtils.Warn(
                        "[NCF-LEISURE-DESTINATION] skipped: " +
                        $"pathfindParameterEntities={queryCount} (expected 1)");
                    m_LastLoggedPathfindQueryCount = queryCount;
                }
                return;
            }
            m_LastLoggedPathfindQueryCount = queryCount;

            Entity entity = m_LeisurePathfindParametersQuery.GetSingletonEntity();
            LeisurePathfindParametersData parameters =
                EntityManager.GetComponentData<LeisurePathfindParametersData>(entity);
            float2 storeFill = parameters.m_StoreFillPenalty;
            float2 capacity = parameters.m_CapacityPenalty;
            float wrongType = parameters.m_WrongLeisureTypePenalty;
            float randomMax = parameters.m_BaseRandomMaxPenalty;
            float2 reserved = parameters.m_ReservedOverflowPenalty;
            RefreshPathfindBaselines(
                entity, storeFill.x, wrongType, randomMax, capacity.y, reserved.y);

            int mode = ShouldUseStrongMode(pressure) ? 2 :
                pressure.StrongCount > 0 || pressure.MediumCount > 0 ? 1 : 0;
            bool hasLeisureDistrict =
                m_LeisureDistrictPresenceQuery.CalculateEntityCount() > 0;

            bool changed = false;

            // A reversed range has no preference to deepen. Leave it to its
            // owner rather than guessing which end means a full store.
            if (storeFill.x <= storeFill.y &&
                math.isfinite(m_StoreFillBias.Baseline))
            {
                float bonus = math.min(
                    mode == 2 ? kStrongFullStoreBonus :
                    mode == 1 ? kMediumFullStoreBonus : 0f,
                    kMaxFullStoreBonus);
                float desired = mode == 0
                    ? m_StoreFillBias.Baseline
                    : m_StoreFillBias.Baseline - bonus;
                if (m_StoreFillBias.TryApply(storeFill.x, desired, out float value))
                {
                    parameters.m_StoreFillPenalty = new float2(value, storeFill.y);
                    changed = true;
                }
            }

            float wrongTypeScale = hasLeisureDistrict
                ? (mode == 2 ? kStrongWrongTypeScale :
                    mode == 1 ? kMediumWrongTypeScale : 1f)
                : (mode == 2 ? kStrongWrongTypeScaleNoDistricts :
                    mode == 1 ? kMediumWrongTypeScaleNoDistricts : 1f);
            if (TryScaleDown(
                    ref m_WrongTypeBias, wrongType, wrongTypeScale,
                    kMinWrongTypePenalty, float.NegativeInfinity, out float newWrongType))
            {
                parameters.m_WrongLeisureTypePenalty = newWrongType;
                changed = true;
            }

            float randomScale = mode == 2 ? kStrongRandomScale :
                mode == 1 ? kMediumRandomScale : 1f;
            if (TryScaleDown(
                    ref m_RandomBias, randomMax, randomScale,
                    kMinRandomPenalty, 0f, out float newRandom))
            {
                parameters.m_BaseRandomMaxPenalty = newRandom;
                changed = true;
            }

            // The occupied end must stay at or above the empty end, or the
            // range stops meaning "fuller costs more". A scale of 1 asks for
            // the baseline, so switching the relief off mid-city puts the
            // value back on the next scan.
            float capacityScale = !Mod.MixedUseCrowdingReliefEnabled ? 1f :
                mode == 2 ? kStrongCapacityScale :
                mode == 1 ? kMediumCapacityScale : 1f;
            if (capacity.x <= capacity.y &&
                TryScaleDown(
                    ref m_CapacityBias, capacity.y, capacityScale,
                    kMinCapacityPenalty, capacity.x, out float newCapacity))
            {
                parameters.m_CapacityPenalty = new float2(capacity.x, newCapacity);
                changed = true;
            }

            // Same guard as the capacity range: x is the cost at the cap and y
            // one capacity's worth beyond it, so y must stay at or above x.
            float reservedScale = !Mod.MixedUseCrowdingReliefEnabled ? 1f :
                mode == 2 ? kStrongReservedScale :
                mode == 1 ? kMediumReservedScale : 1f;
            if (reserved.x <= reserved.y &&
                TryScaleDown(
                    ref m_ReservedBias, reserved.y, reservedScale,
                    kMinReservedPenalty, reserved.x, out float newReserved))
            {
                parameters.m_ReservedOverflowPenalty =
                    new float2(reserved.x, newReserved);
                changed = true;
            }

            if (changed)
            {
                EntityManager.SetComponentData(entity, parameters);
            }

            // Log again whenever anything that picks the values changes, not
            // only the pressure mode.
            int logKey = (mode * 4) + (hasLeisureDistrict ? 2 : 0) +
                (Mod.MixedUseCrowdingReliefEnabled ? 1 : 0);
            if (logKey != m_LastLoggedStoreFillMode)
            {
                m_LastLoggedStoreFillMode = logKey;
                LogUtils.Info(
                    "[NCF-LEISURE-DESTINATION] " +
                    $"mode={mode} leisureDistricts={(hasLeisureDistrict ? 1 : 0)} " +
                    $"crowdingRelief={Mod.MixedUseCrowdingReliefEnabled} " +
                    $"eligible={pressure.EligibleCount} " +
                    $"medium={pressure.MediumCount} strong={pressure.StrongCount} " +
                    $"storeFillX={storeFill.x:F0}->{m_StoreFillBias.LastApplied:F0} " +
                    $"(baseline={m_StoreFillBias.Baseline:F0}) " +
                    $"wrongType={wrongType:F0}->{m_WrongTypeBias.LastApplied:F0} " +
                    $"(baseline={m_WrongTypeBias.Baseline:F0}) " +
                    $"randomMax={randomMax:F0}->{m_RandomBias.LastApplied:F0} " +
                    $"(baseline={m_RandomBias.Baseline:F0}) " +
                    $"capacityY={capacity.y:F0}->{m_CapacityBias.LastApplied:F0} " +
                    $"(baseline={m_CapacityBias.Baseline:F0}) " +
                    $"reservedY={reserved.y:F0}->{m_ReservedBias.LastApplied:F0} " +
                    $"(baseline={m_ReservedBias.Baseline:F0})");
            }
        }

        // Scales a penalty down toward floor without ever raising it above the
        // value NCF found, and never below lowerBound.
        private static bool TryScaleDown(
            ref BiasedValue bias,
            float current,
            float scale,
            float floor,
            float lowerBound,
            out float value)
        {
            value = current;
            float low = math.max(floor, lowerBound);
            if (!math.isfinite(bias.Baseline) || bias.Baseline <= low)
            {
                return false;
            }

            float desired = scale >= 1f
                ? bias.Baseline
                : math.clamp(bias.Baseline * scale, low, bias.Baseline);
            return bias.TryApply(current, desired, out value);
        }

        private void RefreshPathfindBaselines(
            Entity entity,
            float storeFillX,
            float wrongType,
            float randomMax,
            float capacityY,
            float reservedY)
        {
            if (!m_HasPathfindBaselines || entity != m_PathfindParametersEntity)
            {
                m_PathfindParametersEntity = entity;
                m_StoreFillBias.Capture(storeFillX);
                m_WrongTypeBias.Capture(wrongType);
                m_RandomBias.Capture(randomMax);
                m_CapacityBias.Capture(capacityY);
                m_ReservedBias.Capture(reservedY);
                m_HasPathfindBaselines = true;
                m_LastLoggedStoreFillMode = -1;
                LogUtils.Info(
                    "[NCF-LEISURE-DESTINATION] baseline " +
                    $"storeFillX={storeFillX:F1} wrongType={wrongType:F1} " +
                    $"randomMax={randomMax:F1} capacityY={capacityY:F1} " +
                    $"reservedY={reservedY:F1}");
                return;
            }

            bool yielded = m_StoreFillBias.Observe(storeFillX);
            yielded |= m_WrongTypeBias.Observe(wrongType);
            yielded |= m_RandomBias.Observe(randomMax);
            yielded |= m_CapacityBias.Observe(capacityY);
            yielded |= m_ReservedBias.Observe(reservedY);
            if (yielded)
            {
                m_LastLoggedStoreFillMode = -1;
                LogUtils.Info(
                    "[NCF-LEISURE-DESTINATION] yielding to external values " +
                    $"storeFillX={storeFillX:F1}/{m_StoreFillBias.YieldedToExternal} " +
                    $"wrongType={wrongType:F1}/{m_WrongTypeBias.YieldedToExternal} " +
                    $"randomMax={randomMax:F1}/{m_RandomBias.YieldedToExternal} " +
                    $"capacityY={capacityY:F1}/{m_CapacityBias.YieldedToExternal} " +
                    $"reservedY={reservedY:F1}/{m_ReservedBias.YieldedToExternal}");
            }
        }

        private void RestoreDestinationBiasIfOwned()
        {
            if (!m_HasPathfindBaselines ||
                m_PathfindParametersEntity == Entity.Null ||
                !EntityManager.Exists(m_PathfindParametersEntity) ||
                !EntityManager.HasComponent<LeisurePathfindParametersData>(
                    m_PathfindParametersEntity))
            {
                m_StoreFillBias.AppliedByUs = false;
                m_WrongTypeBias.AppliedByUs = false;
                m_RandomBias.AppliedByUs = false;
                m_CapacityBias.AppliedByUs = false;
                m_ReservedBias.AppliedByUs = false;
                return;
            }

            LeisurePathfindParametersData parameters =
                EntityManager.GetComponentData<LeisurePathfindParametersData>(
                    m_PathfindParametersEntity);
            float2 storeFill = parameters.m_StoreFillPenalty;
            float2 capacity = parameters.m_CapacityPenalty;
            float2 reserved = parameters.m_ReservedOverflowPenalty;
            bool restored = false;

            if (m_StoreFillBias.TryRestore(storeFill.x, out float storeFillX))
            {
                parameters.m_StoreFillPenalty = new float2(storeFillX, storeFill.y);
                restored = true;
            }

            if (m_WrongTypeBias.TryRestore(
                    parameters.m_WrongLeisureTypePenalty, out float wrongType))
            {
                parameters.m_WrongLeisureTypePenalty = wrongType;
                restored = true;
            }

            if (m_RandomBias.TryRestore(
                    parameters.m_BaseRandomMaxPenalty, out float randomMax))
            {
                parameters.m_BaseRandomMaxPenalty = randomMax;
                restored = true;
            }

            if (m_CapacityBias.TryRestore(capacity.y, out float capacityY))
            {
                parameters.m_CapacityPenalty = new float2(capacity.x, capacityY);
                restored = true;
            }

            if (m_ReservedBias.TryRestore(reserved.y, out float reservedY))
            {
                parameters.m_ReservedOverflowPenalty =
                    new float2(reserved.x, reservedY);
                restored = true;
            }

            if (restored)
            {
                EntityManager.SetComponentData(
                    m_PathfindParametersEntity, parameters);
                LogUtils.Info(
                    "[NCF-LEISURE-DESTINATION] restored " +
                    $"storeFillX={m_StoreFillBias.Baseline:F0} " +
                    $"wrongType={m_WrongTypeBias.Baseline:F0} " +
                    $"randomMax={m_RandomBias.Baseline:F0} " +
                    $"capacityY={m_CapacityBias.Baseline:F0} " +
                    $"reservedY={m_ReservedBias.Baseline:F0}");
            }
        }

        private void ResetDestinationBiasState()
        {
            m_PathfindParametersEntity = Entity.Null;
            m_StoreFillBias = default;
            m_WrongTypeBias = default;
            m_RandomBias = default;
            m_CapacityBias = default;
            m_ReservedBias = default;
            m_HasPathfindBaselines = false;
            m_LastLoggedStoreFillMode = -1;
            m_LastLoggedPathfindQueryCount = -1;
        }
    }
}
