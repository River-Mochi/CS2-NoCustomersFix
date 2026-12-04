// <copyright file="BenchmarkSpeedSystem.cs" company="River-Mochi">
// Copyright (c) 2026 River-Mochi. All rights reserved.
// Licensed under the GNU General Public License v3.0 or later,
// with the Cities: Skylines II Linking Exception.
// See LICENSE and LICENSE-EXCEPTION in the project root.
// This notice MUST be kept with copies or substantial portions of this code.
// ================= </copyright> ======================

// Separate passive logger: runs with NCF balancing ON or OFF.
#if NCF_PERF_TEST
using System;
using System.Collections.Generic;
using System.Diagnostics;
using Colossal.Serialization.Entities;
using CS2Shared.RiverMochi;
using Game;
using Game.Simulation;
using Unity.Collections;
using Unity.Entities;

namespace NoCustomersFix.Systems
{
    public partial class BenchmarkSpeedSystem : GameSystemBase
    {
        private const int kSampleSeconds = 10;
        private readonly List<float> m_HourlySpeeds = new();
        private SimulationSystem m_SimulationSystem = null!;
        private TimeSystem m_TimeSystem = null!;
        private long m_NextSampleTick;
        private int m_SampledHour = -1;
        private bool m_SampledBalancingEnabled = true;
        private int m_SampledConfiguration = -1;
        private string m_SampledDescription = string.Empty;
        private float m_SampledSelectedSpeed;
        private long m_RunStartTick;
        private EntityQuery m_IconQuery;
        private EntityQuery m_CompanyNotificationQuery;
        private int m_HourStartNec = -1;
        private int m_HourEndNec = -1;

        public override int GetUpdateInterval(SystemUpdatePhase phase)
        {
            return 64;
        }

        protected override void OnCreate()
        {
            base.OnCreate();
            m_SimulationSystem = World.GetOrCreateSystemManaged<SimulationSystem>();
            m_TimeSystem = World.GetOrCreateSystemManaged<TimeSystem>();

            // Match City Watchdog's real notification-icon count.
            m_IconQuery = GetEntityQuery(
                ComponentType.ReadOnly<Game.Notifications.Icon>(),
                ComponentType.ReadOnly<Game.Prefabs.PrefabRef>(),
                ComponentType.Exclude<Game.Common.Deleted>());
            m_CompanyNotificationQuery = GetEntityQuery(
                ComponentType.ReadOnly<Game.Prefabs.CompanyNotificationParameterData>());
        }

        protected override void OnGameLoaded(Context serializationContext)
        {
            base.OnGameLoaded(serializationContext);
            WriteHourlySummary();
            m_HourlySpeeds.Clear();
            m_SampledHour = -1;
            m_HourStartNec = -1;
            m_HourEndNec = -1;
            m_SampledBalancingEnabled = Mod.BalancingEnabled;
            m_SampledConfiguration = -1;
            m_RunStartTick = Stopwatch.GetTimestamp();
            m_NextSampleTick = 0;
            Mod.ApplyBenchmarkModeOnCityLoad();
        }

        protected override void OnDestroy()
        {
            WriteHourlySummary();
            base.OnDestroy();
        }

        protected override void OnUpdate()
        {
            long now = Stopwatch.GetTimestamp();
            int minuteOfDay = (int)(m_TimeSystem.normalizedTime * 1440f);
            int hour = (minuteOfDay / 60) % 24;
            int minute = minuteOfDay % 60;
            float selected = m_SimulationSystem.selectedSpeed;
            float actual = m_SimulationSystem.smoothSpeed;
            bool balancingEnabled = Mod.BalancingEnabled;
            string mode = balancingEnabled ? "ON" : "OFF";

            int configuration = Mod.BenchmarkModeKey;
            bool settingsChanged = m_SampledConfiguration != configuration;
            bool speedChanged = Math.Abs(m_SampledSelectedSpeed - selected) > 0.001f;
            // Observe changes every update, not just once per ten-second sample.
            // Different fixes or requested speeds must never share an average.
            if (m_SampledHour != hour || settingsChanged || speedChanged)
            {
                WriteHourlySummary();
                m_SampledHour = hour;
                m_SampledBalancingEnabled = balancingEnabled;
                m_SampledConfiguration = configuration;
                m_SampledDescription = Mod.BenchmarkModeDescription;
                m_SampledSelectedSpeed = selected;
                m_HourStartNec = -1;
                m_HourEndNec = -1;
                if (settingsChanged)
                {
                    LogUtils.Info("[NCF-BENCHMARK] effective mode=" + mode + " " + m_SampledDescription);
                }
                if (settingsChanged || speedChanged)
                {
                    // Let the game's smoothed-speed estimate settle after a change.
                    m_NextSampleTick = now + kSampleSeconds * Stopwatch.Frequency;
                }
            }

            if (m_NextSampleTick == 0 || now < m_NextSampleTick)
            {
                if (m_NextSampleTick == 0)
                {
                    m_NextSampleTick = now + kSampleSeconds * Stopwatch.Frequency;
                }
                return;
            }
            m_NextSampleTick = now + kSampleSeconds * Stopwatch.Frequency;

            int necIcons = CountNecIcons();
            if (necIcons >= 0)
            {
                if (m_HourStartNec < 0)
                {
                    m_HourStartNec = necIcons;
                }

                m_HourEndNec = necIcons;
            }

            // Supports vanilla speeds and optional speed mods without a dependency.
            if (selected > 0f && !float.IsNaN(actual) && !float.IsInfinity(actual) && actual >= 0f)
            {
                m_HourlySpeeds.Add(actual);
            }

            LogUtils.Info(
                "[NCF-SPEED] " +
                m_SampledDescription + " " +
                $"mode={mode} cityTime={hour:D2}:{minute:D2} " +
                $"selected={selected:F2} actual={actual:F3} " +
                $"frame={m_SimulationSystem.frameIndex} necIcons={necIcons} " +
                $"elapsedRealMinutes={(now - m_RunStartTick) / (60.0 * Stopwatch.Frequency):F2}");
        }

        private int CountNecIcons()
        {
            if (!m_CompanyNotificationQuery.TryGetSingleton(
                    out Game.Prefabs.CompanyNotificationParameterData parameters) ||
                parameters.m_NoCustomersNotificationPrefab == Entity.Null)
            {
                return -1;
            }

            Entity necPrefab = parameters.m_NoCustomersNotificationPrefab;
            int count = 0;
            using NativeArray<Game.Prefabs.PrefabRef> prefabs =
                m_IconQuery.ToComponentDataArray<Game.Prefabs.PrefabRef>(Allocator.Temp);

            for (int i = 0; i < prefabs.Length; i++)
            {
                if (prefabs[i].m_Prefab == necPrefab)
                {
                    count++;
                }
            }

            return count;
        }

        private void WriteHourlySummary()
        {
            if (m_SampledHour < 0 || m_HourlySpeeds.Count == 0)
            {
                return;
            }

            float[] sorted = m_HourlySpeeds.ToArray();
            Array.Sort(sorted);

            double sum = 0;
            for (int i = 0; i < sorted.Length; i++)
            {
                sum += sorted[i];
            }

            int n = sorted.Length;
            double median = n % 2 == 0
                ? (sorted[n / 2 - 1] + sorted[n / 2]) / 2.0
                : sorted[n / 2];

            LogUtils.Info(
                "[NCF-SPEED-HOUR] " +
                $"mode={(m_SampledBalancingEnabled ? "ON" : "OFF")} " +
                m_SampledDescription + " " +
                $"hour={m_SampledHour:D2} selected={m_SampledSelectedSpeed:F2} " +
                $"samples={n} avg={sum / n:F3} median={median:F3} " +
                $"min={sorted[0]:F3} max={sorted[n - 1]:F3} " +
                $"necStart={m_HourStartNec} necEnd={m_HourEndNec}");
            m_HourlySpeeds.Clear();
        }
    }
}
#endif
