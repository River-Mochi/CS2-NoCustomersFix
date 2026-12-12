// <copyright file="LeisureBalanceSystem.Occupancy.cs" company="River-Mochi">
// Copyright (c) 2026 River-Mochi. All rights reserved.
// Licensed under the GNU General Public License v3.0 or later,
// with the Cities: Skylines II Linking Exception.
// See LICENSE and LICENSE-EXCEPTION in the project root.
// This notice MUST be kept with copies or substantial portions of this code.
// ================= </copyright> ======================
using CS2Shared.RiverMochi;
using Game.Prefabs;
using Unity.Entities;
using Unity.Mathematics;

namespace NoCustomersFix.Systems
{
    public partial class LeisureBalanceSystem
    {
        // m_BreakEvenOccupancy is the occupancy a venue's service use is
        // priced against. LeisureUtils.TryGetServiceUsePerDay is its only
        // read site in the whole simulation:
        //
        //   usePerDay = companyProductionPerDay
        //               / max(1, capacity * m_BreakEvenOccupancy)
        //
        // so it is a pure divisor on how much Service one visitor consumes
        // and it touches nothing else: not production, employment, pricing
        // or pathfinding.
        //
        // Shipped value is 0.75. Measured 24-hour capacity-weighted occupancy
        // on the 65-icon test city ran 6.5-38.8% for standalone leisure
        // groups, so venues are billed against an occupancy they do not come
        // close to reaching, and their Service pile never drains. 0.60 raises
        // consumption per visitor by 25%, which takes the mean clearance
        // workload on ordinary venues from 89 visitor-hours to 71.
        //
        // Only strong mode applies it. Once pressure falls to medium the city
        // has few enough warnings left that vanilla pricing should resume.
        private const float kStrongBreakEvenOccupancy = 0.60f;
        private const float kBreakEvenEpsilon = 0.0005f;

        private Entity m_BreakEvenEntity;
        private float m_BaselineBreakEven;
        private float m_LastBreakEven;
        private bool m_HasBreakEvenBaseline;
        private bool m_BreakEvenOwned;
        private bool m_BreakEvenYielded;

        private void ApplyBreakEvenOccupancy(LeisurePressure pressure)
        {
#if NCF_PERF_TEST
            if (!Mod.LeisureBoostEnabled) return;
#endif
            if (m_BreakEvenYielded || m_LeisureConfigQuery.CalculateEntityCount() != 1) return;
            Entity entity = m_LeisureConfigQuery.GetSingletonEntity();
            LeisureConfigData config = EntityManager.GetComponentData<LeisureConfigData>(entity);
            float current = config.m_BreakEvenOccupancy;
            if (!m_HasBreakEvenBaseline || entity != m_BreakEvenEntity)
            {
                m_BreakEvenEntity = entity;
                m_BaselineBreakEven = current;
                m_LastBreakEven = current;
                m_HasBreakEvenBaseline = true;
                m_BreakEvenOwned = false;
                LogUtils.Info($"[NCF-LEISURE-OCCUPANCY] baseline={current:F3}");
            }
            else if (math.abs(current - m_LastBreakEven) > kBreakEvenEpsilon)
            {
                // Another mod owns this value now. Leave it alone for the
                // rest of the session rather than fighting over it.
                m_BreakEvenOwned = false;
                m_BreakEvenYielded = true;
                LogUtils.Info($"[NCF-LEISURE-OCCUPANCY] yielding to external value={current:F3}");
                return;
            }

            // Never raise it: a higher value would make venues consume less
            // and is the opposite of relief. If a city ships below our target
            // already, the baseline wins.
            float desired = ShouldUseStrongMode(pressure)
                ? math.min(kStrongBreakEvenOccupancy, m_BaselineBreakEven)
                : m_BaselineBreakEven;

            if (math.abs(desired - current) > kBreakEvenEpsilon)
            {
                config.m_BreakEvenOccupancy = desired;
                EntityManager.SetComponentData(entity, config);
                LogUtils.Info(
                    $"[NCF-LEISURE-OCCUPANCY] breakEven={current:F3}->{desired:F3} " +
                    $"baseline={m_BaselineBreakEven:F3} " +
                    $"usePerVisitorScale={m_BaselineBreakEven / math.max(0.0001f, desired):F2}");
            }
            m_LastBreakEven = desired;
            m_BreakEvenOwned = math.abs(desired - m_BaselineBreakEven) > kBreakEvenEpsilon;
#if NCF_PERF_TEST
            if (m_HasDiagnosticConfig)
                m_DiagnosticLeisureConfig.m_BreakEvenOccupancy = desired;
#endif
        }

        private void RestoreBreakEvenOccupancy()
        {
            if (!m_BreakEvenOwned || !EntityManager.Exists(m_BreakEvenEntity) ||
                !EntityManager.HasComponent<LeisureConfigData>(m_BreakEvenEntity)) return;
            LeisureConfigData config = EntityManager.GetComponentData<LeisureConfigData>(m_BreakEvenEntity);
            if (math.abs(config.m_BreakEvenOccupancy - m_LastBreakEven) <= kBreakEvenEpsilon)
            {
                config.m_BreakEvenOccupancy = m_BaselineBreakEven;
                EntityManager.SetComponentData(m_BreakEvenEntity, config);
                LogUtils.Info($"[NCF-LEISURE-OCCUPANCY] restored={m_BaselineBreakEven:F3}");
            }
            m_BreakEvenOwned = false;
        }

        private void ResetBreakEvenOccupancy()
        {
            m_BreakEvenEntity = Entity.Null;
            m_BaselineBreakEven = 0f;
            m_LastBreakEven = 0f;
            m_HasBreakEvenBaseline = false;
            m_BreakEvenOwned = false;
            m_BreakEvenYielded = false;
        }
    }
}
