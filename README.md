# 🛒 Not Enough Customers Fix (NCF)

A Cities: Skylines II mod to reduce excessive **Not Enough Customers (NEC)** warnings in commercial buildings.

## Why this mod?

Shops can keep producing Service faster than customers can use it, especially when many citizens are at work or school.

Vanilla starts slowing production at 80% full Service, but shops can still reach the critical 90% NEC threshold.

### Signature buildings crowd out your small shops

Measured in a 19,400-household test city: **8 signature leisure buildings out
of 79 held 51% of every visitor seat in town.**

The game also decides whether a venue looks busy by *percentage* full rather
than by empty seats. A 180-seat signature venue that is only a third full
still reads as quiet and keeps attracting customers. A 3-seat corner cafe that
is two thirds full reads as packed and gets skipped.

So the big landmarks take the customers the little shops needed, and the
little shops are the ones that end up with the icon. NCF already eases the
crowding penalty that does this, but it cannot change how large signature
buildings are. **If your city is full of signature buildings, keeping fewer of
them leaves more customers for ordinary businesses.**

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

| elapsed | NEC | build |
| --- | --- | --- |
| 0 min | 65 | release |
| ~25 min | **25** | release |

Measured on the shipping release build at simulation speed 4, stopped at 25
minutes while the count was still falling. 25 is where the test ended, not
where the city settles.

**Times depend on the simulation speed your machine actually reaches, not the
speed you select.** This run averaged about 1.7x against a selected 4x. On a
slower machine the same work takes proportionally longer, because the backlog
is a fixed amount of visiting that has to happen. In game time it was roughly
20 game hours to go from 65 to 30.

Leisure is slower by nature, not by choice. A leisure venue's unused service
only falls when citizens actually visit it, so a backlog built up over a
city's lifetime has to be consumed rather than corrected. NCF raises the
share of citizens who seek leisure and steers them toward the fullest
venues, but it will not clear an icon that real customers have not earned.

Lowering the occupancy that venue service use is priced against, while shops
are struggling, roughly doubled the clearing rate on this city: 1.75 icons per
game hour against 1.09 for the build without it. That measurement is in game
hours rather than minutes so it does not depend on the machine.

NCF's own cost falls as the city heals rather than rising: across this run
the pressure scan dropped from 190 ms to 110 ms per 256 updates, the leisure
scan from 88 ms to 44 ms per 64 scans, and the retail snapshot to zero once
goods warnings had drained. Simulation speed averaged 1.8 to 2.2 at speed 4,
with a worst sample of 0.94.

### What is left over is meant to be left over

Where these cities were run until the count stopped falling, what stayed
warned was oversized venues rather than broken ones — mostly signature
buildings, including a 1,050-room hotel sitting at 39 occupied rooms. NCF
does not hide an icon that a building has genuinely earned.

### Earlier game versions

- **130k city:** 165 NEC → 4 after ~30 minutes.
- **90k city (6:10 AM test save, already partly corrected):** ~50 NEC → 7 in
  the 0.6.4 test. An earlier save had ~335 NEC before NCF reduced them.

### How long to allow

- Goods and retail icons: **15–30 minutes**, as in earlier versions.
- A deep leisure backlog on a 1.6.4 save: most of it goes in the **first 30
  to 45 minutes**; allow **one to three hours** for the tail. It improves
  steadily the whole time. Leave the city running at normal or fast speed.

## Compatibility

- Cities: Skylines II 1.7.x source compatibility; in-game balancing still needs validation.
- **Realistic Signature Buildings:** works well together, no shared values. RSB
  reduces how many customers signature buildings soak up (building specs); NCF
  steers customers between venues (pathfinding parameters). Different halves of
  the same problem.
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
