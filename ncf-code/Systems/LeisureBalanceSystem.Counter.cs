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
        private const int kMaximumCounterThreshold = 15;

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
            // source default of 13. The physical-trip roll in
            // CitizenBehaviorSystem marks most seekers satisfied and sets
            // their counter to 15 without a visit, so any limit below 15
            // blocks precisely those citizens from trying again. Strong goes
            // to 15, the ceiling of the field's own 4-bit storage, so they
            // re-enter the seek loop instead of waiting out the counter
            // decay; medium keeps a light easing. Like the wellbeing
            // threshold this field is read in exactly one place, the seek
            // gate, so raising it cannot change happiness.
            int extra = ShouldUseStrongMode(pressure) ? 6 :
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
