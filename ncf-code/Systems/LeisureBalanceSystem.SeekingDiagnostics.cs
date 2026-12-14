// <copyright file="LeisureBalanceSystem.SeekingDiagnostics.cs" company="River-Mochi">
// Copyright (c) 2026 River-Mochi. All rights reserved.
// Licensed under the GNU General Public License v3.0 or later,
// with the Cities: Skylines II Linking Exception.
// See LICENSE and LICENSE-EXCEPTION in the project root.
// This notice MUST be kept with copies or substantial portions of this code.
// ================= </copyright> ======================

// Read-only, once per game hour or requested report. No per-frame citizen scan.
#if NCF_PERF_TEST
using System;
using System.Reflection;
using System.Text;
using CS2Shared.RiverMochi;
using Game.Agents;
using Game.Citizens;
using Game.Pathfind;
using Game.Prefabs;
using Game.Simulation;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;

namespace NoCustomersFix.Systems
{
    public partial class LeisureBalanceSystem
    {
        private uint m_LastSeekDiagnosticFrame;
        private int m_LastSeekDiagnosticConfig;
        private int m_LastSeekDiagnosticThreshold;
        private int m_LastSeekDiagnosticFactor;
        private int m_LastSeekDiagnosticCounter;
        private long m_LastSeekRollTotal;
        private bool m_HasSeekRollTotal;
        private bool m_VanillaCountersUnavailable;
        private VanillaLeisureCounters? m_SearchCounters;
        private VanillaLeisureCounters? m_TargetCounters;

        private void ResetSeekDiagnostics()
        {
            m_LastSeekDiagnosticFrame = 0;
            m_HasSeekRollTotal = false;
            m_VanillaCountersUnavailable = false;
            m_SearchCounters = null;
            m_TargetCounters = null;
            ResetCandidateTrace();
        }

        private void LogSeekDiagnostics(int desiredFactor)
        {
            if (!m_HasDiagnosticConfig)
            {
                return;
            }

            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            uint frame = World.GetExistingSystemManaged<SimulationSystem>().frameIndex;
            int threshold = m_DiagnosticLeisureConfig.m_LeisureWellbeingThreshold;
            int config = Mod.BenchmarkModeKey;
            bool comparable = m_LastSeekDiagnosticFrame != 0 &&
                frame >= m_LastSeekDiagnosticFrame && config == m_LastSeekDiagnosticConfig &&
                threshold == m_LastSeekDiagnosticThreshold && desiredFactor == m_LastSeekDiagnosticFactor &&
                m_LastSeekDiagnosticCounter == m_DiagnosticLeisureConfig.m_LeisureCounterSeekThreshold;
            uint elapsedFrames = comparable ? frame - m_LastSeekDiagnosticFrame : 0;
            int report = m_RecordOnDemandReport ? m_LastReportGeneration : 0;
            string context = $"hour={m_TargetDiagnosticHour:D2} report={report} frame={frame} " +
                $"windowFrames={elapsedFrames} comparable={comparable} config={config}";

            LogResidentSeekGates(context, frame, threshold);

            // GetSeekCounts completes the game's writer. These successes occur
            // BEFORE population-based trip skipping, not on arrival at a shop.
            CitizenBehaviorSystem behavior = World.GetExistingSystemManaged<CitizenBehaviorSystem>();
            if (behavior != null)
            {
                NativeArray<int> counts = behavior.GetSeekCounts();
                long total = 0;
                for (int i = 0; i < counts.Length; i++)
                {
                    total += counts[i];
                }
                long delta = comparable && m_HasSeekRollTotal && total >= m_LastSeekRollTotal
                    ? total - m_LastSeekRollTotal : -1;
                LogUtils.Info($"[NCF-LEISURE-SEEK-ROLLS] {context} " +
                    $"passedTotal={total} passedDelta={delta} beforePopulationSkip=true");
                m_LastSeekRollTotal = total;
                m_HasSeekRollTotal = true;
            }

            LogVanillaSearchCounters(context, comparable);
            LogPathfindParameters(context);
            LogCandidateTrace(context);
            double elapsedMs = (System.Diagnostics.Stopwatch.GetTimestamp() - started) *
                1000.0 / System.Diagnostics.Stopwatch.Frequency;
            LogUtils.Info($"[NCF-PERF-SEEK-DIAGNOSTICS] {context} scanMs={elapsedMs:F2}");
            m_LastSeekDiagnosticFrame = frame;
            m_LastSeekDiagnosticConfig = config;
            m_LastSeekDiagnosticThreshold = threshold;
            m_LastSeekDiagnosticFactor = desiredFactor;
            m_LastSeekDiagnosticCounter = m_DiagnosticLeisureConfig.m_LeisureCounterSeekThreshold;
        }

        private void LogResidentSeekGates(string context, uint frame, int threshold)
        {
            EntityManager.CompleteDependencyBeforeRO<Household>();
            EntityManager.CompleteDependencyBeforeRO<LeisureSeekerCooldown>();
            ComponentLookup<Household> households = SystemAPI.GetComponentLookup<Household>(true);
            ComponentLookup<LeisureSeekerCooldown> cooldowns =
                SystemAPI.GetComponentLookup<LeisureSeekerCooldown>(true);
            int baseline = m_HasWellbeingBaseline ? m_BaselineWellbeingThreshold : threshold;
            int counterLimit = m_DiagnosticLeisureConfig.m_LeisureCounterSeekThreshold;
            int baselineCounter = m_HasCounterBaseline ? m_BaselineCounterThreshold : counterLimit;
            int residents = 0;
            int baselineEligible = 0;
            int currentEligible = 0;
            int newlyEligible = 0;
            int cooldownBlocked = 0;
            int cooldownUnknown = 0;
            long counterSum = 0;
            long qualitySum = 0;
            // Meter eligibility only. Work, sleep, homelessness, health, and
            // existing travel/activity can still prevent or alter seeking.
            foreach ((RefRO<Citizen> citizen, RefRO<HouseholdMember> member, Entity entity) in
                SystemAPI.Query<RefRO<Citizen>, RefRO<HouseholdMember>>()
                    .WithNone<Game.Common.Deleted, Game.Tools.Temp>()
                    .WithEntityAccess())
            {
                if (!households.TryGetComponent(member.ValueRO.m_Household, out var household) ||
                    (household.m_Flags & HouseholdFlags.MovedIn) == 0 ||
                    (household.m_Flags & (HouseholdFlags.Tourist | HouseholdFlags.Commuter)) != 0)
                {
                    continue;
                }
                residents++;
                int counter = citizen.ValueRO.GetLeisureCounter();
                int wellbeing = citizen.ValueRO.GetLeisureWellbeing();
                counterSum += counter;
                qualitySum += citizen.ValueRO.GetLeisureQuality();
                bool baselinePass = counter <= baselineCounter && wellbeing < baseline;
                if (baselinePass)
                {
                    baselineEligible++;
                }
                if (counter > counterLimit || wellbeing >= threshold)
                {
                    continue;
                }
                currentEligible++;
                if (!baselinePass)
                {
                    newlyEligible++;
                }
                if (!cooldowns.TryGetComponent(entity, out var cooldown))
                {
                    cooldownUnknown++;
                }
                else if (frame < cooldown.m_EndFrame)
                {
                    cooldownBlocked++;
                }
            }

            int population = SystemAPI.TryGetSingleton<Game.City.Population>(out var pop)
                ? pop.m_Population : -1;
            float reduction = m_DiagnosticServiceUse.m_EconomyParameters.m_TrafficReduction;
            float physicalChance = -1f;
            if (population >= 0 && reduction >= 0f && math.isfinite(reduction))
            {
                int limit = math.min(CitizenBehaviorSystem.kMinLeisurePossibility,
                    UnityEngine.Mathf.RoundToInt(200f / math.max(1f, math.sqrt(reduction * population))));
                // Vanilla skips if NextInt(100) > limit, so zero also passes.
                physicalChance = math.clamp(limit + 1, 0, 100);
            }
            LogUtils.Info($"[NCF-LEISURE-GATES] {context} residents={residents} " +
                $"baselineThreshold={baseline} threshold={threshold} baselineCounterLimit={baselineCounter} counterLimit={counterLimit} meterEligibleBaseline={baselineEligible} " +
                $"meterEligibleCurrent={currentEligible} newlyMeterEligible={newlyEligible} " +
                $"eligibleOnCooldown={cooldownBlocked} eligibleCooldownUnknown={cooldownUnknown} " +
                $"meanCounter={(residents > 0 ? (double)counterSum / residents : -1):F2} " +
                $"meanQuality={(residents > 0 ? (double)qualitySum / residents : -1):F2} " +
                $"population={population} trafficReduction={reduction:F6} " +
                $"residentPhysicalTripChancePct={physicalChance:F1} meterSnapshotOnly=true");
        }

        private void LogPathfindParameters(string context)
        {
            if (m_LeisurePathfindParametersQuery.CalculateEntityCount() != 1)
            {
                return;
            }
            LeisurePathfindParametersData p =
                m_LeisurePathfindParametersQuery.GetSingleton<LeisurePathfindParametersData>();
            LogUtils.Info($"[NCF-LEISURE-PATH-CONFIG] {context} " +
                $"storeFill=({p.m_StoreFillPenalty.x:F1},{p.m_StoreFillPenalty.y:F1}) " +
                $"wrongType={p.m_WrongLeisureTypePenalty:F1} randomMax={p.m_BaseRandomMaxPenalty:F1} " +
                $"capacity=({p.m_CapacityPenalty.x:F1},{p.m_CapacityPenalty.y:F1}) " +
                $"capacityHardCap={p.m_CapacityHardCapMultiplier:F2} " +
                $"reservedOverflow=({p.m_ReservedOverflowPenalty.x:F1},{p.m_ReservedOverflowPenalty.y:F1}) " +
                $"districtBonus={p.m_DistrictLeisureBonus:F1}");
        }

        private void LogVanillaSearchCounters(string context, bool comparable)
        {
            if (m_VanillaCountersUnavailable)
            {
                return;
            }
            try
            {
                // No public getters exist in 1.7. Read the same counters as the
                // game's debug UI, after completing their explicit writer jobs.
                // Never change, clear, retain, or dispose the native arrays.
                if (m_SearchCounters == null)
                {
                    m_SearchCounters = new VanillaLeisureCounters(
                        World.GetExistingSystemManaged<LeisureSystem>(), "m_WriteDeps",
                        new[] { "m_RequestedLeisureTypes", "m_ResultLeisureTypes", "m_SearchOutcomes",
                            "m_SearchTargetAvailability", "m_OutsideSearchTargetAvailability" },
                        new[] { "requestedType", "resultType", "searchOutcome", "targetAvailability",
                            "outsideTargetAvailability" },
                        new[] { typeof(LeisureType), typeof(LeisureType), typeof(LeisureSystem.LeisureSearchOutcome),
                            typeof(PathTargetAvailability), typeof(PathTargetAvailability) });
                    m_TargetCounters = new VanillaLeisureCounters(
                        World.GetExistingSystemManaged<PathfindSetupSystem>(), "m_LeisureWatchDeps",
                        new[] { "m_LeisureTargetRejections", "m_LeisureNoTargetReasons" },
                        new[] { "candidateOutcome", "noTargetReason" },
                        new[] { typeof(CitizenPathfindSetup.LeisureTargetRejection),
                            typeof(CitizenPathfindSetup.LeisureTargetRejection) });
                }
                m_SearchCounters.Log(context, comparable);
                m_TargetCounters!.Log(context, comparable);
            }
            catch (Exception ex)
            {
                // A changed game layout must only disable these extra logs.
                m_VanillaCountersUnavailable = true;
                LogUtils.Warn("[NCF-LEISURE-COUNTERS] unavailable; other diagnostics continue.", ex);
            }
        }

        private sealed class VanillaLeisureCounters
        {
            private readonly object m_Owner;
            private readonly FieldInfo m_Writers;
            private readonly FieldInfo[] m_Fields;
            private readonly string[] m_Labels;
            private readonly Type[] m_Enums;
            private readonly int[][] m_Previous;

            public VanillaLeisureCounters(object owner, string writers, string[] fields,
                string[] labels, Type[] enums)
            {
                m_Owner = owner ?? throw new InvalidOperationException("Vanilla system unavailable.");
                m_Writers = FindField(owner.GetType(), writers, typeof(JobHandle));
                m_Fields = new FieldInfo[fields.Length];
                m_Previous = new int[fields.Length][];
                m_Labels = labels;
                m_Enums = enums;
                for (int i = 0; i < fields.Length; i++)
                {
                    m_Fields[i] = FindField(owner.GetType(), fields[i], typeof(NativeArray<int>));
                }
            }

            private static FieldInfo FindField(Type owner, string name, Type expectedType)
            {
                FieldInfo? field = owner.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
                if (field == null || field.FieldType != expectedType)
                {
                    throw new InvalidOperationException($"Unexpected vanilla counter layout: {owner.Name}.{name}");
                }
                return field;
            }

            public void Log(string context, bool comparable)
            {
                ((JobHandle)m_Writers.GetValue(m_Owner)).Complete();
                for (int f = 0; f < m_Fields.Length; f++)
                {
                    NativeArray<int> counters = (NativeArray<int>)m_Fields[f].GetValue(m_Owner);
                    if (!counters.IsCreated)
                    {
                        throw new InvalidOperationException("Vanilla counters are not allocated.");
                    }
                    int[] previous = m_Previous[f];
                    bool validDelta = comparable && previous != null && previous.Length == counters.Length;
                    if (previous == null || previous.Length != counters.Length)
                    {
                        previous = new int[counters.Length];
                        m_Previous[f] = previous;
                    }
                    for (int i = 0; i < counters.Length; i++)
                    {
                        if (counters[i] < previous[i])
                        {
                            validDelta = false;
                        }
                    }
                    var values = new StringBuilder();
                    long total = 0;
                    long delta = 0;
                    for (int i = 0; i < counters.Length; i++)
                    {
                        int value = counters[i];
                        int change = validDelta ? value - previous[i] : -1;
                        total += value;
                        delta += change;
                        if (i > 0) values.Append(',');
                        // The game's no-target summary uses index zero for
                        // requests with no accepted candidate, not Accepted.
                        string name = m_Labels[f] == "noTargetReason" && i == 0
                            ? "NoTargetRequests"
                            : Enum.GetName(m_Enums[f], Enum.ToObject(m_Enums[f], i)) ?? i.ToString();
                        values.Append(name);
                        values.Append(':').Append(value).Append('/').Append(change);
                        previous[i] = value;
                    }
                    LogUtils.Info($"[NCF-LEISURE-COUNTERS] {context} kind={m_Labels[f]} " +
                        $"validDelta={validDelta} sumCounters={total} sumDeltas={(validDelta ? delta : -1)} " +
                        $"format=total/delta counts={values}");
                }
            }
        }
    }
}
#endif
