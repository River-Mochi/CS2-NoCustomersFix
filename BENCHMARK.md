# NCF benchmark mode (developer-only)

Build **Release PERF TEST**, not Debug:

```bash
dotnet build ncf-code/NoCustomersFix.csproj -c Release -p:NCFPerfTest=true -t:Rebuild
```

The PERF TEST DLL includes **Options > No Customers Fix (Perf Test) > Benchmark** controls for overall balancing and, independently, household correction, leisure seeking, production relief, and hotel bookings. All are ON by default. Overall OFF overrides the individual controls.

The **Diagnostics** group shows the loaded mod name, full assembly version and short binary ID. **Open NCF log** opens the mod log, or the Logs folder if the log does not exist yet. **Write detailed NEC report** records a one-time snapshot after the next simulation update. It includes every warned Meals, Entertainment, Recreation and Lodging venue (up to 256 per resource), with the actual property entity ID for Scene Explorer, mixed-use residential capacity, service and stock, price multiplier, visitor occupancy and company counters. It also counts current leisure destination assignments by type, including parks; these are a snapshot, not trips per hour. Press it while the city is running, then search the log for `[NCF-REPORT-LEISURE]` and the matching `report=` number on `[NCF-NEC-TARGET]` lines. The button also refreshes the resource-level demand/activity snapshot.

- **ON** (default): NCF balances Commercial, Leisure, Hotels and production, and logs simulation speed.
- **OFF**: The balancing systems skip new corrections; read-only demand, activity, path, leisure, hotel, and speed diagnostics continue. A pending employee restoration from an ON-to-OFF switch is completed safely.

**Switching ON/OFF takes effect immediately, even with a city loaded.** No game restart needed. For a fair comparison, reload the **same original save** between trials; do not overwrite that save.

Suggested procedure: Use the same game speed in every trial; no speed mod is needed. Load the same original save and run through matching morning and evening game hours. Repeat from a fresh load with overall balancing OFF, then try single controls OFF to isolate each contribution. Keep zoning, taxes, and the playset fixed. A newly loaded save can have a large NEC backlog, so record both the early decline and the persistent count after several game hours.

Log records:

- `[NCF-BENCHMARK]`: current mode at city load and live toggle changes
- `[NCF-SPEED]`: effective fix configuration, city time, selected and actual game speed, frame, NEC icon count, and real minutes since load every ~10 seconds
- `[NCF-SPEED-HOUR]`: for each game hour and fixed requested speed, sample count, mean, median, min and max actual speed, plus the NEC icon count at the first and last samples. Pausing or changing a switch starts a new window.
- `[NCF-DEMAND]` and `[NCF-ACTIVITY]`: hourly warning counts, unused Service, game demand, and sampled company price/customer/financial counters by resource; the counters are snapshots with different reset periods, not hourly sale totals.
- `[NCF-LEISURE-STATE]`, `[NCF-NEC-TARGET]`, `[NCF-HOTEL-CAPACITY]`: hourly leisure warning categories, visitor capacity and calculated Service use for sampled warning venues, and hotel room/occupancy context. `property=` is the building entity; `notification=` is the NEC icon entity. Occupied rooms are tourist households, not individual tourists.
- `[NCF-PATH]`: sampled queued buyer, online, in-person, virtual, shopping travel, and leisure path states. These are current states, not completed purchase or failure rates.
- `[NCF-PERF-*]`: detailed workload timing when balancing is ON

The mode and speed monitor are excluded completely from ordinary public Release builds:

```bash
dotnet build ncf-code/NoCustomersFix.csproj -c Release -p:NCFPerfTest=false -t:Rebuild
```

**Benchmark OFF** is not an unmodded game. The `necIcons` field counts active No Customers notification icon entities using the same prefab-match method as City Watchdog, for both modes. A saved game can already contain shopping needs or hotel reservations from an earlier NCF-ON session; disabling NCF prevents new corrections but does not undo existing state. For a true vanilla baseline, run the original save without NCF installed.
