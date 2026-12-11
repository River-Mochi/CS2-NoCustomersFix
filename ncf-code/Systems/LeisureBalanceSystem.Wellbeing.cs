// <copyright file="LeisureBalanceSystem.Wellbeing.cs" company="River-Mochi">
// Copyright (c) 2026 River-Mochi. All rights reserved.
// Licensed under the GNU General Public License v3.0 or later,
// with the Cities: Skylines II Linking Exception.
// See LICENSE and LICENSE-EXCEPTION in the project root.
// This notice MUST be kept with copies or substantial portions of this code.
// ================= </copyright> ======================

// In 1.7 the leisure seek roll is gated by wellbeing before the random
// factor is consulted. Ease that gate under widespread commercial pressure.

using CS2Shared.RiverMochi;
using Game.Prefabs;
using Unity.Entities;
using Unity.Mathematics;

namespace NoCustomersFix.Systems
{
    public partial class LeisureBalanceSystem
    {
        private const int kMaximumWellbeingThreshold = 160;

        private EntityQuery m_LeisureConfigQuery;
        private Entity m_LeisureConfigEntity = Entity.Null;
        private int m_BaselineWellbeingThreshold;
        private int m_LastAppliedWellbeingThreshold;
        private int m_LastLoggedWellbeingMode = -1;
        private int m_LastLoggedLeisureConfigCount = -1;
        private bool m_HasWellbeingBaseline;
        private bool m_WellbeingAppliedByUs;
        private bool m_YieldWellbeingToExternal;

        private void ApplyWellbeingThreshold(LeisurePressure pressure)
        {
#if NCF_PERF_TEST
            if (!Mod.LeisureBoostEnabled)
            {
                return;
            }
#endif
            if (m_YieldWellbeingToExternal)
            {
                return;
            }
            int count = m_LeisureConfigQuery.CalculateEntityCount();
            if (count != 1)
            {
                if (count != m_LastLoggedLeisureConfigCount)
                {
                    LogUtils.Warn(
                        "[NCF-LEISURE-WELLBEING] skipped: " +
                        $"leisureConfigEntities={count} (expected 1)");
                    m_LastLoggedLeisureConfigCount = count;
                }
                return;
            }
            m_LastLoggedLeisureConfigCount = count;

            Entity entity = m_LeisureConfigQuery.GetSingletonEntity();
            LeisureConfigData config =
                EntityManager.GetComponentData<LeisureConfigData>(entity);
            int current = config.m_LeisureWellbeingThreshold;
            RefreshWellbeingBaseline(entity, current);
            if (m_YieldWellbeingToExternal ||
                m_BaselineWellbeingThreshold <= 0 ||
                m_BaselineWellbeingThreshold >= kMaximumWellbeingThreshold)
            {
                return;
            }

            int mode = ShouldUseStrongMode(pressure) ? 2 :
                pressure.StrongCount > 0 || pressure.MediumCount > 0 ? 1 : 0;
            // A citizen who passes the seek roll but fails the physical-trip
            // roll in CitizenBehaviorSystem is handed SetLeisureCounter(15)
            // and returns satisfied without visiting anything. Leisure
            // wellbeing is counter * quality, so those citizens land near
            // 15 * quality (about 119 at the mean quality observed in test
            // cities). A strong threshold below that figure locks exactly
            // the citizens the boost just created out of their next attempt,
            // leaving them to wait out the counter decay in
            // CitizenHappinessSystem. Double the baseline instead: 152 from
            // the 1.7 default of 76, which clears quality up to 10 and still
            // sits inside kMaximumWellbeingThreshold. This field is read in
            // exactly one place, the seek gate, so raising it cannot change
            // happiness or the leisure wellbeing curve.
            int desired = mode == 2
                ? math.min(kMaximumWellbeingThreshold,
                    m_BaselineWellbeingThreshold * 2)
                : mode == 1
                    ? math.min(kMaximumWellbeingThreshold,
                        (m_BaselineWellbeingThreshold * 5 + 3) / 4)
                    : m_BaselineWellbeingThreshold;

            if (desired != current)
            {
                config.m_LeisureWellbeingThreshold = desired;
                EntityManager.SetComponentData(entity, config);
            }
#if NCF_PERF_TEST
            if (m_HasDiagnosticConfig)
            {
                m_DiagnosticLeisureConfig.m_LeisureWellbeingThreshold = desired;
            }
#endif
            m_LastAppliedWellbeingThreshold = desired;
            m_WellbeingAppliedByUs = mode != 0;

            if (mode != m_LastLoggedWellbeingMode)
            {
                m_LastLoggedWellbeingMode = mode;
                LogUtils.Info(
                    "[NCF-LEISURE-WELLBEING] " +
                    $"mode={mode} eligible={pressure.EligibleCount} " +
                    $"medium={pressure.MediumCount} strong={pressure.StrongCount} " +
                    $"threshold={current}->{desired} " +
                    $"baseline={m_BaselineWellbeingThreshold}");
            }
        }

        private void RefreshWellbeingBaseline(Entity entity, int current)
        {
            if (!m_HasWellbeingBaseline || entity != m_LeisureConfigEntity)
            {
                m_LeisureConfigEntity = entity;
                m_BaselineWellbeingThreshold = current;
                m_LastAppliedWellbeingThreshold = current;
                m_HasWellbeingBaseline = true;
                m_WellbeingAppliedByUs = false;
                m_YieldWellbeingToExternal = false;
                m_LastLoggedWellbeingMode = -1;
                LogUtils.Info(
                    "[NCF-LEISURE-WELLBEING] baseline " +
                    $"threshold={current}");
                return;
            }

            if (m_WellbeingAppliedByUs)
            {
                if (current == m_LastAppliedWellbeingThreshold)
                {
                    return;
                }

                // A later writer has taken ownership of the value.
                m_BaselineWellbeingThreshold = current;
                m_LastAppliedWellbeingThreshold = current;
                m_WellbeingAppliedByUs = false;
                m_YieldWellbeingToExternal = true;
                m_LastLoggedWellbeingMode = -1;
                LogUtils.Info(
                    "[NCF-LEISURE-WELLBEING] yielding to external value " +
                    $"threshold={current}");
                return;
            }

            if (current != m_BaselineWellbeingThreshold)
            {
                // Preserve a later change from the game or another mod.
                m_BaselineWellbeingThreshold = current;
                m_LastAppliedWellbeingThreshold = current;
                m_WellbeingAppliedByUs = false;
                m_YieldWellbeingToExternal = true;
                m_LastLoggedWellbeingMode = -1;
                LogUtils.Info(
                    "[NCF-LEISURE-WELLBEING] yielding to external value " +
                    $"threshold={current}");
            }
        }

        private void RestoreWellbeingThresholdIfOwned()
        {
            if (!m_HasWellbeingBaseline || !m_WellbeingAppliedByUs ||
                m_LeisureConfigEntity == Entity.Null ||
                !EntityManager.Exists(m_LeisureConfigEntity) ||
                !EntityManager.HasComponent<LeisureConfigData>(
                    m_LeisureConfigEntity))
            {
                return;
            }

            LeisureConfigData config =
                EntityManager.GetComponentData<LeisureConfigData>(
                    m_LeisureConfigEntity);
            if (config.m_LeisureWellbeingThreshold ==
                m_LastAppliedWellbeingThreshold)
            {
                config.m_LeisureWellbeingThreshold =
                    m_BaselineWellbeingThreshold;
                EntityManager.SetComponentData(m_LeisureConfigEntity, config);
                LogUtils.Info(
                    "[NCF-LEISURE-WELLBEING] restored " +
                    $"threshold={m_LastAppliedWellbeingThreshold}->" +
                    $"{m_BaselineWellbeingThreshold}");
            }
            m_WellbeingAppliedByUs = false;
        }

        private void ResetWellbeingThresholdState()
        {
            m_LeisureConfigEntity = Entity.Null;
            m_BaselineWellbeingThreshold = 0;
            m_LastAppliedWellbeingThreshold = 0;
            m_LastLoggedWellbeingMode = -1;
            m_LastLoggedLeisureConfigCount = -1;
            m_HasWellbeingBaseline = false;
            m_WellbeingAppliedByUs = false;
            m_YieldWellbeingToExternal = false;
        }
    }
}
