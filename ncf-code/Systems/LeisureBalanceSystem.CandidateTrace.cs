// <copyright file="LeisureBalanceSystem.CandidateTrace.cs" company="River-Mochi">
// Copyright (c) 2026 River-Mochi. All rights reserved.
// Licensed under the GNU General Public License v3.0 or later,
// with the Cities: Skylines II Linking Exception.
// See LICENSE and LICENSE-EXCEPTION in the project root.
// This notice MUST be kept with copies or substantial portions of this code.
// ================= </copyright> ======================

// Read-only aggregate over vanilla's own per-candidate trace. Measurement
// only: nothing here changes a game value.
#if NCF_PERF_TEST
using CS2Shared.RiverMochi;
using Game.Citizens;
using Game.Common;
using Game.Simulation;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace NoCustomersFix.Systems
{
    public partial class LeisureBalanceSystem
    {
        // CitizenPathfindSetup records a LeisureCandidate for every provider it
        // scores, accepted or rejected, but only for citizens that already
        // carry the buffer (:281, :450-463). Vanilla's own
        // LeisureSearchTraceSystem would tag every citizen in the city, so NCF
        // tags a fixed sample instead and leaves that system disabled.
        //
        // The whole trace costs nothing while no citizen carries the buffer:
        // CitizenPathfindSetup checks an empty query once per setup (:1645) and
        // skips allocating the record queue.
        private const int kTraceSampleSize = 256;

        private EntityQuery m_TracedCitizenQuery;
        private EntityQuery m_UntracedCitizenQuery;
        private bool m_CandidateTraceRequested;

        private void CreateCandidateTraceQueries()
        {
            m_TracedCitizenQuery = GetEntityQuery(
                ComponentType.ReadOnly<LeisureCandidate>(),
                ComponentType.Exclude<Deleted>(),
                ComponentType.Exclude<Temp>());

            // Mirrors LeisureSearchTraceSystem's own query, so the sample is
            // drawn from the citizens vanilla would have traced.
            m_UntracedCitizenQuery = GetEntityQuery(
                ComponentType.ReadOnly<Citizen>(),
                ComponentType.ReadOnly<HouseholdMember>(),
                ComponentType.Exclude<LeisureSearchInfo>(),
                ComponentType.Exclude<Deleted>(),
                ComponentType.Exclude<Temp>());
        }

        private void ResetCandidateTrace()
        {
            m_CandidateTraceRequested = false;
        }

        // Tag through the barrier, never with EntityManager here: adding the
        // buffer is a structural change and this runs mid-diagnostic, with
        // other chunk reads still live.
        private void RequestCandidateTrace()
        {
            if (m_CandidateTraceRequested)
            {
                return;
            }

            Game.EndFrameBarrier barrier =
                World.GetExistingSystemManaged<Game.EndFrameBarrier>();

            if (barrier == null ||
                m_UntracedCitizenQuery.IsEmptyIgnoreFilter)
            {
                return;
            }

            NativeArray<Entity> candidates =
                m_UntracedCitizenQuery.ToEntityArray(Allocator.Temp);
            int take = math.min(kTraceSampleSize, candidates.Length);
            EntityCommandBuffer commands = barrier.CreateCommandBuffer();

            for (int index = 0; index < take; index++)
            {
                commands.AddComponent(
                    candidates[index], in LeisureSearchTraceSystem.kTraceComponents);
            }

            candidates.Dispose();
            m_CandidateTraceRequested = true;

            LogUtils.Info(
                $"[NCF-LEISURE-TRACE] tagging citizens={take} " +
                "(buffers fill from the next leisure search)");
        }

        // LeisureSystem clears each traced citizen's buffer at the start of
        // their next search (LeisureSystem.cs:1085-1088), so a buffer holds one
        // search's candidates, not a growing history.
        private void LogCandidateTrace(string context)
        {
            RequestCandidateTrace();

            if (m_TracedCitizenQuery.IsEmptyIgnoreFilter)
            {
                return;
            }

            NativeArray<Entity> traced =
                m_TracedCitizenQuery.ToEntityArray(Allocator.Temp);
            int tracedCitizens = traced.Length;

            int citizensWithCandidates = 0;
            int candidates = 0;
            int accepted = 0;
            int full = 0;
            int notEnoughService = 0;
            int noPathTarget = 0;
            int reservedFiring = 0;
            int reservedOverCapacity = 0;
            int occupancyAtOrOverCap = 0;
            double reservedSum = 0;
            double capacitySum = 0;
            double occupancySum = 0;
            double claimedSum = 0;
            float reservedMax = 0f;
            float claimedMax = 0f;
            int scored = 0;

            for (int index = 0; index < traced.Length; index++)
            {
                if (!EntityManager.HasBuffer<LeisureCandidate>(traced[index]))
                {
                    continue;
                }

                DynamicBuffer<LeisureCandidate> buffer =
                    EntityManager.GetBuffer<LeisureCandidate>(
                        traced[index], isReadOnly: true);

                if (buffer.Length == 0)
                {
                    continue;
                }

                citizensWithCandidates++;
                candidates += buffer.Length;

                for (int slot = 0; slot < buffer.Length; slot++)
                {
                    LeisureCandidate candidate = buffer[slot];

                    switch (candidate.m_Outcome)
                    {
                        case CitizenPathfindSetup.LeisureTargetRejection.Accepted:
                            accepted++;
                            break;
                        case CitizenPathfindSetup.LeisureTargetRejection.Full:
                            full++;
                            break;
                        case CitizenPathfindSetup.LeisureTargetRejection.NotEnoughService:
                            notEnoughService++;
                            break;
                        case CitizenPathfindSetup.LeisureTargetRejection.NoPathTarget:
                            noPathTarget++;
                            break;
                    }

                    // -1 means the provider reported no capacity at all, so
                    // neither occupancy curve ran for it.
                    if (candidate.m_Occupancy == -1f)
                    {
                        continue;
                    }

                    scored++;
                    occupancySum += candidate.m_Occupancy;
                    claimedSum += candidate.m_ClaimedOccupancy;
                    capacitySum += candidate.m_CapacityPenalty;
                    reservedSum += candidate.m_ReservedPenalty;
                    claimedMax = math.max(claimedMax, candidate.m_ClaimedOccupancy);

                    if (candidate.m_Occupancy >= 1f)
                    {
                        occupancyAtOrOverCap++;
                    }

                    if (candidate.m_ReservedPenalty > 0f)
                    {
                        reservedFiring++;
                        reservedMax = math.max(reservedMax, candidate.m_ReservedPenalty);

                        if (candidate.m_ReservedPenalty > candidate.m_CapacityPenalty)
                        {
                            reservedOverCapacity++;
                        }
                    }
                }
            }

            traced.Dispose();

            double scoredDivisor = scored > 0 ? scored : 1;

            LogUtils.Info(
                $"[NCF-LEISURE-TRACE] {context} tracedCitizens={tracedCitizens} " +
                $"citizensWithCandidates={citizensWithCandidates} " +
                $"candidates={candidates} scored={scored} " +
                $"accepted={accepted} full={full} " +
                $"notEnoughService={notEnoughService} noPathTarget={noPathTarget} " +
                $"occupancyAtOrOverCap={occupancyAtOrOverCap} " +
                $"reservedFiring={reservedFiring} " +
                $"reservedOverCapacity={reservedOverCapacity} " +
                $"meanReserved={reservedSum / scoredDivisor:F1} " +
                $"maxReserved={reservedMax:F1} " +
                $"meanCapacityPenalty={capacitySum / scoredDivisor:F1} " +
                $"meanOccupancy={occupancySum / scoredDivisor:F3} " +
                $"meanClaimed={claimedSum / scoredDivisor:F3} " +
                $"maxClaimed={claimedMax:F3}");
        }
    }
}
#endif
