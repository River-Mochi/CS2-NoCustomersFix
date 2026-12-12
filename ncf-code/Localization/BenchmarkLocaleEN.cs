// <copyright file="BenchmarkLocaleEN.cs" company="River-Mochi">
// Copyright (c) 2026 River-Mochi. All rights reserved.
// Licensed under the GNU General Public License v3.0 or later,
// with the Cities: Skylines II Linking Exception.
// See LICENSE and LICENSE-EXCEPTION in the project root.
// This notice MUST be kept with copies or substantial portions of this code.
// ================= </copyright> ======================

#if NCF_PERF_TEST
using System.Collections.Generic;
using Colossal;
using NoCustomersFix.Settings;

namespace NoCustomersFix.Localization
{
    public class BenchmarkLocaleEN : IDictionarySource
    {
        private readonly BenchmarkSettings m_Settings;

        public BenchmarkLocaleEN(BenchmarkSettings settings)
        {
            m_Settings = settings;
        }

        public IEnumerable<KeyValuePair<string, string>> ReadEntries(
            IList<IDictionaryEntryError> errors,
            Dictionary<string, int> indexCounts)
        {
            return new Dictionary<string, string>
            {
                { m_Settings.GetSettingsLocaleID(), "No Customers Fix (Perf Test)" },
                { m_Settings.GetOptionTabLocaleID("Benchmark"), "Benchmark" },
                { m_Settings.GetOptionGroupLocaleID("Mode"), "Test Mode" },
                { m_Settings.GetOptionGroupLocaleID("Diagnostics"), "Diagnostics" },
                { m_Settings.GetOptionLabelLocaleID(nameof(BenchmarkSettings.LoadedBuild)), "Loaded build" },
                { m_Settings.GetOptionDescLocaleID(nameof(BenchmarkSettings.LoadedBuild)),
                    "Full assembly version and a short binary ID. The ID changes when the compiled DLL changes." },
                { m_Settings.GetOptionLabelLocaleID(nameof(BenchmarkSettings.WriteDetailedReport)), "Write detailed NEC report" },
                { m_Settings.GetOptionDescLocaleID(nameof(BenchmarkSettings.WriteDetailedReport)),
                    "Writes a one-time snapshot to NoCustomersFix.log on the next scheduled simulation update. " +
                    "Includes warned leisure shops, their property IDs, mixed-use status, capacity, visitors, price and customer counters. " +
                    "Also includes resident seeking gates and the game's leisure search outcomes. " +
                    "These diagnostics and mixed-use totals are logged automatically each game hour." },
                { m_Settings.GetOptionLabelLocaleID(nameof(BenchmarkSettings.OpenLog)), "Open NCF log" },
                { m_Settings.GetOptionDescLocaleID(nameof(BenchmarkSettings.OpenLog)),
                    "Opens NoCustomersFix.log, or the Logs folder if the file is not available yet." },
                { m_Settings.GetOptionLabelLocaleID(nameof(BenchmarkSettings.EnableBalancing)),
                    "NCF balancing enabled" },
                { m_Settings.GetOptionDescLocaleID(nameof(BenchmarkSettings.EnableBalancing)),
                    "ON: NCF balancing plus diagnostic logging.\n" +
                    "OFF: diagnostic logging only; no NCF balancing.\n" +
                    "Changes apply immediately. Reload the original save for a fair comparison." },
                { m_Settings.GetOptionLabelLocaleID(nameof(BenchmarkSettings.DeferHotelBookingToTourismOverhaul)),
                    "Skip NCF hotel bookings when another tourism mod handles them" },
                { m_Settings.GetOptionDescLocaleID(nameof(BenchmarkSettings.DeferHotelBookingToTourismOverhaul)),
                    "ON (recommended): NCF leaves tourist hotel bookings to Tourism Overhaul or Custom Tourism when their booking systems are active.\n" +
                    "OFF (testing only): NCF may also book hotels, risking duplicate handling.\n" +
                    "This setting does not modify other mods. Reload the original save for comparisons." },
                { m_Settings.GetOptionLabelLocaleID(nameof(BenchmarkSettings.EnableProductionRelief)),
                    "NCF production relief enabled" },
                { m_Settings.GetOptionDescLocaleID(nameof(BenchmarkSettings.EnableProductionRelief)),
                    "ON: temporarily limits the workforce used to calculate production when shops have excess service and stock. " +
                    "Mixed-use shops receive earlier relief based on their commercial share. " +
                    "Employees are restored immediately; hiring targets are not changed.\n" +
                    "OFF leaves production to vanilla. Reload the original save for comparisons." },
                { m_Settings.GetOptionLabelLocaleID(nameof(BenchmarkSettings.EnableHouseholdCorrection)),
                    "NCF household shopping correction enabled" },
                { m_Settings.GetOptionDescLocaleID(nameof(BenchmarkSettings.EnableHouseholdCorrection)),
                    "Adds capped needs only after vanilla leaves a household without goods or a shopping need. " +
                    "OFF leaves all new household needs to the game. Existing requests are not erased. Reload the original save." },
                { m_Settings.GetOptionLabelLocaleID(nameof(BenchmarkSettings.EnableLeisureBoost)),
                    "NCF leisure seeking boost enabled" },
                { m_Settings.GetOptionDescLocaleID(nameof(BenchmarkSettings.EnableLeisureBoost)),
                    "Adjusts the leisure seek roll, wellbeing threshold, and leisure-counter threshold under commercial pressure. " +
                    "OFF restores the values NCF changed. " +
                    "Vanilla still chooses destinations, including parks. Reload the original save." },
                { m_Settings.GetOptionLabelLocaleID(nameof(BenchmarkSettings.EnableLeisureDestinationBias)),
                    "NCF leisure destination bias enabled" },
                { m_Settings.GetOptionDescLocaleID(nameof(BenchmarkSettings.EnableLeisureDestinationBias)),
                    "While many shops are struggling, strengthens vanilla's preference for leisure venues with unused " +
                    "service, narrows the random spread between candidates, and eases the wrong-activity-type " +
                    "penalty. The crowding relief for mixed-use venues has its own option below. " +
                    "The wrong-activity-type penalty is eased far more in a city with no leisure district, where the " +
                    "activity types a district provides cannot be satisfied at all. All of it fades back to vanilla as " +
                    "service drains. Travel distance, visitor capacity and the full-venue cap still apply. " +
                    "OFF restores the pathfinding values NCF changed. Reload the original save for a fair comparison." },
                { m_Settings.GetOptionLabelLocaleID(nameof(BenchmarkSettings.EnableMixedUseCrowdingRelief)),
                    "NCF mixed-use crowding relief enabled" },
                { m_Settings.GetOptionDescLocaleID(nameof(BenchmarkSettings.EnableMixedUseCrowdingRelief)),
                    "Part of the leisure destination bias, separated so it can be compared on its own. " +
                    "A shop renting in a mixed-use building gets about a third of the visitor capacity it would " +
                    "have standing alone, while the crowding penalty in leisure pathfinding counts how full a " +
                    "venue is rather than how many places are left. A three-seat venue with two visitors therefore " +
                    "looks crowded at the occupancy it needs to break even, while a large venue with the same two " +
                    "visitors looks empty. This eases that penalty while many shops are struggling, which mostly " +
                    "reaches small venues; a large park sits near the empty end either way. The full-venue cap is " +
                    "not changed, so no venue takes more visitors than vanilla allows. " +
                    "OFF leaves the crowding penalty exactly as vanilla set it." },
                { m_Settings.GetOptionLabelLocaleID(nameof(BenchmarkSettings.EnableLeisureSpendRelief)),
                    "NCF leisure spend relief enabled" },
                { m_Settings.GetOptionDescLocaleID(nameof(BenchmarkSettings.EnableLeisureSpendRelief)),
                    "While many shops are struggling, lowers the break-even occupancy a leisure venue is "
                    + "measured against, so each visitor already inside buys more. Vanilla asks a venue to keep "
                    + "three quarters of its visitor capacity filled, averaged over a whole day, before its "
                    + "customers use up what its workforce produces; the day and night cycle alone keeps many "
                    + "venues near half that, so unused service climbs however many customers arrive. This does "
                    + "not send anyone anywhere and adds no pathfinding: it changes what a visit is worth, and "
                    + "the sale stays real, with the goods leaving the shop, the money leaving the household and "
                    + "the charge capped by the stock actually on the shelf. It fades back to vanilla as the "
                    + "warnings clear. OFF restores the value NCF changed." },
                { m_Settings.GetOptionLabelLocaleID(nameof(BenchmarkSettings.EnableHotelBooking)),
                    "NCF hotel bookings enabled" },
                { m_Settings.GetOptionDescLocaleID(nameof(BenchmarkSettings.EnableHotelBooking)),
                    "Books existing tourist households into struggling hotels. OFF leaves new bookings to vanilla or tourism mods. " +
                    "Existing reservations remain. Reload the original save." },
            };
        }

        public void Unload()
        {
        }
    }
}
#endif
