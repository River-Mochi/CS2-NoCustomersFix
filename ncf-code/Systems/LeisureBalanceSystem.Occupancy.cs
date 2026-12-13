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
        // Occupancy a venue's Service use is priced against.
        // - only read site is LeisureUtils.TryGetServiceUsePerDay:
        //   usePerDay = production / max(1, capacity * breakEven)
        // - pure divisor on consumption per visitor, nothing else
        // - shipped 0.75, but measured occupancy was 6.5-38.8% standalone
        // - 0.60 = 25% more drain per visitor, 89 -> 71 visitor-hours
        // - strong mode only; medium hands it back to vanilla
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
                // Someone else wrote it. Back off for the session, don't fight.
                m_BreakEvenOwned = false;
                m_BreakEvenYielded = true;
                LogUtils.Info($"[NCF-LEISURE-OCCUPANCY] yielding to external value={current:F3}");
                return;
            }

            // min() so we never raise it - higher = less drain = wrong way.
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
