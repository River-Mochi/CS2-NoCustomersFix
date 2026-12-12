// <copyright file="LeisureBalanceSystem.Counter.cs" company="River-Mochi">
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
        private const int kMaximumCounterThreshold = 13;

        private Entity m_CounterEntity;
        private int m_BaselineCounterThreshold;
        private int m_LastCounterThreshold;
        private bool m_HasCounterBaseline;
        private bool m_CounterOwned;
        private bool m_CounterYielded;

        private void ApplyCounterThreshold(LeisurePressure pressure)
        {
#if NCF_PERF_TEST
            if (!Mod.LeisureBoostEnabled) return;
#endif
            if (m_CounterYielded || m_LeisureConfigQuery.CalculateEntityCount() != 1) return;
            Entity entity = m_LeisureConfigQuery.GetSingletonEntity();
            LeisureConfigData config = EntityManager.GetComponentData<LeisureConfigData>(entity);
            int current = config.m_LeisureCounterSeekThreshold;
            if (!m_HasCounterBaseline || entity != m_CounterEntity)
            {
                m_CounterEntity = entity;
                m_BaselineCounterThreshold = current;
                m_LastCounterThreshold = current;
                m_HasCounterBaseline = true;
                m_CounterOwned = false;
                LogUtils.Info($"[NCF-LEISURE-COUNTER] baseline={current}");
            }
            else if (current != m_LastCounterThreshold)
            {
                m_CounterOwned = false;
                m_CounterYielded = true;
                LogUtils.Info($"[NCF-LEISURE-COUNTER] yielding to external value={current}");
                return;
            }
            if (m_BaselineCounterThreshold < 0 ||
                m_BaselineCounterThreshold >= kMaximumCounterThreshold)
            {
                return;
            }

            // Test cities report a runtime baseline of 9, not the prefab
            // source default of 13. Full (15) and almost-full (14) citizens
            // must stay blocked by this gate, and that is deliberate.
            //
            // The physical-trip roll in CitizenBehaviorSystem marks most
            // seekers satisfied and sets their counter to 15 without a
            // visit, which makes raising this limit to 15 look free. It is
            // not. GainLeisure clamps a visit to gain = min(gain, 15 -
            // counter) and SpendLeisure ends the stay the moment the counter
            // reaches 15, so a citizen who arrives already full drains a
            // single update of service and leaves again. Letting them travel
            // was measured on a 65-icon test city: the churn held venue
            // visitor slots, present visitors ran past capacity (192 against
            // 120 on mixed recreation), and 44% of leisure searches then
            // failed to find any destination.
            // Strong goes to the kMaximumCounterThreshold cap. A citizen at
            // counter 13 still has 15 - 13 = 2 points of gain left, so the
            // visit is a real one and GainLeisure does not clamp it to zero
            // the way a 14 or 15 arrival is clamped. That distinction is why
            // 13 is safe and the measured 15 was not.
            int extra = ShouldUseStrongMode(pressure) ? 4 :
                pressure.StrongCount > 0 || pressure.MediumCount > 0 ? 1 : 0;
            int desired = math.min(
                kMaximumCounterThreshold, m_BaselineCounterThreshold + extra);
            if (desired != current)
            {
                config.m_LeisureCounterSeekThreshold = desired;
                EntityManager.SetComponentData(entity, config);
                LogUtils.Info($"[NCF-LEISURE-COUNTER] threshold={current}->{desired} baseline={m_BaselineCounterThreshold}");
            }
            m_LastCounterThreshold = desired;
            m_CounterOwned = desired != m_BaselineCounterThreshold;
#if NCF_PERF_TEST
            if (m_HasDiagnosticConfig)
                m_DiagnosticLeisureConfig.m_LeisureCounterSeekThreshold = desired;
#endif
        }

        private void RestoreCounterThreshold()
        {
            if (!m_CounterOwned || !EntityManager.Exists(m_CounterEntity) ||
                !EntityManager.HasComponent<LeisureConfigData>(m_CounterEntity)) return;
            LeisureConfigData config = EntityManager.GetComponentData<LeisureConfigData>(m_CounterEntity);
            if (config.m_LeisureCounterSeekThreshold == m_LastCounterThreshold)
            {
                config.m_LeisureCounterSeekThreshold = m_BaselineCounterThreshold;
                EntityManager.SetComponentData(m_CounterEntity, config);
                LogUtils.Info($"[NCF-LEISURE-COUNTER] restored={m_BaselineCounterThreshold}");
            }
            m_CounterOwned = false;
        }

        private void ResetCounterThreshold()
        {
            m_CounterEntity = Entity.Null;
            m_BaselineCounterThreshold = 0;
            m_LastCounterThreshold = 0;
            m_HasCounterBaseline = false;
            m_CounterOwned = false;
            m_CounterYielded = false;
        }
    }
}
