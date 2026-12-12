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
        // Never spend below this, whatever a future edit asks for. The field
        // is a citywide multiplier, so it reaches healthy venues too, and the
        // failure mode on the far side is a venue that sells its stock faster
        // than it can restock: service hits zero, SpendLeisure sets the
        // provider-failed flag and turns visitors away. That is a worse bug
        // than the icon this lever is meant to clear.
        private const float kMinimumBreakEvenOccupancy = 0.50f;

        // Strong mode spends 1.25x the vanilla rate per present visitor,
        // medium about 1.10x. Deliberately the small end of what the measured
        // shortfall suggests, because the multiplier is uniform.
        private const float kStrongBreakEvenOccupancy = 0.60f;
        private const float kMediumBreakEvenOccupancy = 0.68f;

        private const float kBreakEvenEpsilon = 0.0005f;

        private Entity m_SpendEntity;
        private float m_BaselineBreakEven;
        private float m_LastBreakEven;
        private bool m_HasSpendBaseline;
        private bool m_SpendOwned;
        private bool m_SpendYielded;

        private void ApplyBreakEvenOccupancy(LeisurePressure pressure)
        {
#if NCF_PERF_TEST
            if (!Mod.LeisureSpendReliefEnabled) return;
#endif
            if (m_SpendYielded || m_LeisureConfigQuery.CalculateEntityCount() != 1) return;
            Entity entity = m_LeisureConfigQuery.GetSingletonEntity();
            LeisureConfigData config = EntityManager.GetComponentData<LeisureConfigData>(entity);
            float current = config.m_BreakEvenOccupancy;
            if (!m_HasSpendBaseline || entity != m_SpendEntity)
            {
                m_SpendEntity = entity;
                m_BaselineBreakEven = current;
                m_LastBreakEven = current;
                m_HasSpendBaseline = true;
                m_SpendOwned = false;
                LogUtils.Info($"[NCF-LEISURE-SPEND] baseline={current:F3}");
            }
            else if (math.abs(current - m_LastBreakEven) > kBreakEvenEpsilon)
            {
                m_SpendOwned = false;
                m_SpendYielded = true;
                LogUtils.Info($"[NCF-LEISURE-SPEND] yielding to external value={current:F3}");
                return;
            }
            if (!math.isfinite(m_BaselineBreakEven) ||
                m_BaselineBreakEven <= kMinimumBreakEvenOccupancy)
            {
                return;
            }

            // How a leisure venue gets paid, from LeisureUtils:
            //
            //   usePerDay = companyProductionPerDay
            //               / max(1, capacity * m_BreakEvenOccupancy)
            //
            // and SpendLeisure charges usePerDay / citizenUpdatesPerDay for
            // every update a visitor is present. Consumption is billed by
            // occupied visitor-time, not by how many customers come through
            // the door, so faster turnover cannot help: one visitor staying
            // twenty updates drains exactly what twenty visitors staying one
            // update each do, minus the slots left empty while each new one
            // travels, plus a pathfind apiece. Raising the seek rate to force
            // that churn was measured on a 65-icon test city and consumed
            // LESS service than leaving it alone. See the comments in the
            // Counter and Wellbeing partials.
            //
            // At the shipped 0.75 a venue must average three quarters of its
            // visitor capacity filled, over a whole day, to consume what its
            // workforce produces. Hourly samples from that city, averaged
            // across a full day cycle rather than taken at the evening peak:
            //
            //   Entertainment, mixed     49.9 of 52  = 96%  -> 84% unused
            //   Recreation, standalone  176.6 of 396 = 45%  -> 94% unused
            //
            // Entertainment runs above break-even and cleared its icons.
            // Recreation averages 45% against a 75% requirement, so service
            // accumulates no matter how many customers arrive: the day/night
            // cycle alone caps the average, and a thirty point shortfall is
            // arithmetic rather than behaviour. That is the floor every seek
            // lever ran into at 88% citywide unused service.
            //
            // Lowering the field moves break-even down to where the venues
            // actually sit, which raises spend per present visitor with no
            // extra trips, no extra pathfinding and no new scan cost. The
            // field is read in exactly one place, so it cannot reach
            // happiness, the leisure wellbeing curve or commutes, and the
            // game's own ServiceCompany tooltip names it as the authority for
            // leisure service use. The sale stays real: SpendLeisureJob moves
            // the goods out of the company, the money from the household to
            // the company, and clamps the charge to the stock actually on the
            // shelf, so no venue sells what it does not have.
            float desired = ShouldUseStrongMode(pressure) ? kStrongBreakEvenOccupancy :
                pressure.StrongCount > 0 || pressure.MediumCount > 0 ? kMediumBreakEvenOccupancy :
                m_BaselineBreakEven;
            desired = math.clamp(
                desired, kMinimumBreakEvenOccupancy, m_BaselineBreakEven);
            if (math.abs(desired - current) > kBreakEvenEpsilon)
            {
                config.m_BreakEvenOccupancy = desired;
                EntityManager.SetComponentData(entity, config);
                LogUtils.Info(
                    $"[NCF-LEISURE-SPEND] breakEven={current:F3}->{desired:F3} " +
                    $"baseline={m_BaselineBreakEven:F3} " +
                    $"spendMultiplier={m_BaselineBreakEven / desired:F2}");
            }
            m_LastBreakEven = desired;
            m_SpendOwned =
                math.abs(desired - m_BaselineBreakEven) > kBreakEvenEpsilon;
#if NCF_PERF_TEST
            if (m_HasDiagnosticConfig)
                m_DiagnosticLeisureConfig.m_BreakEvenOccupancy = desired;
#endif
        }

        private void RestoreBreakEvenOccupancy()
        {
            if (!m_SpendOwned || !EntityManager.Exists(m_SpendEntity) ||
                !EntityManager.HasComponent<LeisureConfigData>(m_SpendEntity)) return;
            LeisureConfigData config =
                EntityManager.GetComponentData<LeisureConfigData>(m_SpendEntity);
            if (math.abs(config.m_BreakEvenOccupancy - m_LastBreakEven) <=
                kBreakEvenEpsilon)
            {
                config.m_BreakEvenOccupancy = m_BaselineBreakEven;
                EntityManager.SetComponentData(m_SpendEntity, config);
                LogUtils.Info($"[NCF-LEISURE-SPEND] restored={m_BaselineBreakEven:F3}");
            }
            m_SpendOwned = false;
        }

        private void ResetBreakEvenOccupancy()
        {
            m_SpendEntity = Entity.Null;
            m_BaselineBreakEven = 0f;
            m_LastBreakEven = 0f;
            m_HasSpendBaseline = false;
            m_SpendOwned = false;
            m_SpendYielded = false;
        }
    }
}
