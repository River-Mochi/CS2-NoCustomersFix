# 🛒 Not Enough Customers Fix (NCF)

A Cities: Skylines II mod to reduce excessive **Not Enough Customers (NEC)** warnings in commercial buildings.

## Why this mod?

Shops can keep producing Service faster than customers can use it, especially when many citizens are at work or school.

Vanilla starts slowing production at 80% full Service, but shops can still reach the critical 90% NEC threshold.

## Features

- **Preventive balancing:** Starts reducing production at 80% unused Service and applies strong relief at 84%.
- **Adaptive production:** Slows production when shops are too full.
- **Shopping demand:** Uses existing households, not fake shoppers; caps added shopping needs at 24 per active update and targets 88% unused Service.
- **Leisure:** Helps Meals, Entertainment, and Recreation.
- **Hotels:** Best-effort balancing using existing tourists.
- **Performance:** Burst-optimized processing and reduced scanning.
- **1.7 compatibility:** Keeps vanilla price and destination selection in control. Shopping correction backs off after repeated scans with no added needs.
- No Harmony patches or Options settings required.

## Test Results

### 1.7.0 — existing saves carried over from 1.6.4

1.7.0 produces two different kinds of NEC icon, and they clear at very
different speeds. Both tests below ran on cities built before 1.7.0, with
every fix enabled and no leisure district drawn.

**Goods and retail shops — 52,700 households, 239 NEC at load**

| elapsed | NEC |
| --- | --- |
| 0 min | 239 |
| 3.6 min | 153 |
| 8.3 min | 31 |
| 15.3 min | **8** |

216 of the 239 icons were goods shops (Beverages, Food, Textiles,
Pharmaceuticals, Electronics and so on), with 79% of households carrying
unmet needs. This is the shortfall NCF has always corrected, and it still
clears in minutes.

**Leisure venues — 19,400 households, 65 NEC at load, all leisure**

| elapsed | NEC |
| --- | --- |
| 0 min | 65 |
| 24 min | 50 |
| 90 min | 30 |
| 173 min | **4** |

Entertainment 12 → 0, Meals 27 → 0, Recreation 26 → 4. The citywide leisure
sector started at 94.7% unused service.

Leisure is slower by nature, not by choice. A leisure venue's unused service
only falls when citizens actually visit it, so a backlog built up over a
city's lifetime has to be consumed rather than corrected. NCF raises the
share of citizens who seek leisure and steers them toward the fullest
venues, but it will not clear an icon that real customers have not earned.

The 24-minute and 173-minute rows come from different builds; the later
seek-rate work roughly halved the early curve and was measured to 44 icons.

### What is left over is meant to be left over

In both cities the remaining icons were oversized venues rather than broken
ones — mostly signature buildings, including a 1,050-room hotel sitting at
39 occupied rooms. NCF does not hide an icon that a building has genuinely
earned.

### Earlier game versions

- **130k city:** 165 NEC → 4 after ~30 minutes.
- **90k city (6:10 AM test save, already partly corrected):** ~50 NEC → 7 in
  the 0.6.4 test. An earlier save had ~335 NEC before NCF reduced them.

### How long to allow

- Goods and retail icons: **15–30 minutes**, as in earlier versions.
- A deep leisure backlog on a 1.6.4 save: **one to three hours**, improving
  steadily the whole time. Leave the city running at normal or fast speed.

## Compatibility

- Cities: Skylines II 1.7.x source compatibility; in-game balancing still needs validation.
- Safe to remove; vanilla balancing resumes.
- Back up your saves when testing new mods.

## Credits

- **RiverMochi:** Author
- **Sunny Scunny:** Testing

## License

GPL-3.0-or-later with the Cities: Skylines II Linking Exception.
See [LICENSE](LICENSE) and [LICENSE-EXCEPTION](LICENSE-EXCEPTION).

## Feedback

Issues and suggestions are welcome on [GitHub](https://github.com/River-Mochi/CS2-NoCustomersFix).
