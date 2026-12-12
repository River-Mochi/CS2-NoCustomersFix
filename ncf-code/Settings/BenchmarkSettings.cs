// <copyright file="BenchmarkSettings.cs" company="River-Mochi">
// Copyright (c) 2026 River-Mochi. All rights reserved.
// Licensed under the GNU General Public License v3.0 or later,
// with the Cities: Skylines II Linking Exception.
// See LICENSE and LICENSE-EXCEPTION in the project root.
// This notice MUST be kept with copies or substantial portions of this code.
// ================= </copyright> ======================

// Developer-only Options toggle. Not compiled into public Release builds.
#if NCF_PERF_TEST
using Colossal.IO.AssetDatabase;
using CS2Shared.RiverMochi;
using Game.Modding;
using Game.Settings;
using System;
using System.Diagnostics;
using System.IO;
using Colossal.Logging;

namespace NoCustomersFix.Settings
{
    [FileLocation("ModsSettings/NoCustomersFix/Benchmark")]
    [SettingsUITabOrder("Benchmark")]
    [SettingsUIGroupOrder("Mode", "Diagnostics")]
    public class BenchmarkSettings : ModSetting
    {
        public BenchmarkSettings(IMod mod)
            : base(mod)
        {
            SetDefaults();
        }

        [SettingsUISection("Benchmark", "Mode")]
        [SettingsUISetter(typeof(BenchmarkSettings), nameof(OnBalancingChanged))]
        public bool EnableBalancing { get; set; }

        [SettingsUISection("Benchmark", "Mode")]
        public bool DeferHotelBookingToTourismOverhaul { get; set; }

        [SettingsUISection("Benchmark", "Mode")]
        public bool EnableProductionRelief { get; set; }

        [SettingsUISection("Benchmark", "Mode")]
        public bool EnableHouseholdCorrection { get; set; }

        [SettingsUISection("Benchmark", "Mode")]
        public bool EnableLeisureBoost { get; set; }

        [SettingsUISection("Benchmark", "Mode")]
        public bool EnableLeisureDestinationBias { get; set; }

        [SettingsUISection("Benchmark", "Mode")]
        [SettingsUIDisableByCondition(
            typeof(BenchmarkSettings), nameof(IsDestinationBiasOff))]
        public bool EnableMixedUseCrowdingRelief { get; set; }

        [SettingsUISection("Benchmark", "Mode")]
        public bool EnableLeisureSpendRelief { get; set; }

        [SettingsUISection("Benchmark", "Mode")]
        public bool EnableHotelBooking { get; set; }

        [SettingsUISection("Benchmark", "Diagnostics")]
        public string LoadedBuild => Mod.ModName + " v" + Mod.PerfBuildIdentity + " (PERF)";

        [SettingsUIButton]
        [SettingsUISection("Benchmark", "Diagnostics")]
        public bool WriteDetailedReport
        {
            set
            {
                if (value)
                {
                    Mod.RequestDiagnosticReport();
                }
            }
        }

        [SettingsUIButton]
        [SettingsUISection("Benchmark", "Diagnostics")]
        public bool OpenLog
        {
            set
            {
                if (!value)
                {
                    return;
                }

                try
                {
                    string folder = LogManager.kDefaultLogPath;
                    string file = Path.Combine(folder, Mod.ModId + ".log");
                    string path = File.Exists(file) ? file : folder;
                    if (!File.Exists(path) && !Directory.Exists(path))
                    {
                        LogUtils.Warn("[NCF-REPORT] Log file and folder are unavailable.");
                        return;
                    }

                    Process.Start(new ProcessStartInfo(path)
                    {
                        UseShellExecute = true,
                        ErrorDialog = false,
                    });
                }
                catch (Exception ex)
                {
                    LogUtils.Warn("[NCF-REPORT] Could not open log.", ex);
                }
            }
        }

        // The crowding relief rides on the destination bias, so it has
        // nothing to act on while that is off.
        public bool IsDestinationBiasOff()
        {
            return !EnableBalancing || !EnableLeisureDestinationBias;
        }

        private void OnBalancingChanged(bool enabled)
        {
            LogUtils.Info(
                "[NCF-BENCHMARK] toggle changed to " +
                (enabled ? "ON" : "OFF") + " (applies immediately)");
        }

        public override void SetDefaults()
        {
            EnableBalancing = true;
            DeferHotelBookingToTourismOverhaul = true;
            EnableProductionRelief = true;
            EnableHouseholdCorrection = true;
            EnableLeisureBoost = true;
            EnableLeisureDestinationBias = true;
            EnableMixedUseCrowdingRelief = true;
            EnableLeisureSpendRelief = true;
            EnableHotelBooking = true;
        }
    }
}
#endif
