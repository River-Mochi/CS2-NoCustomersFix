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

| elapsed | NEC |
| --- | --- |
| 0 min | 65 |
| 18 min | 50 |
| 28 min | 40 |
| 34 min | 30 |
| 40 min | **23** |

Entertainment 11 → 2, Meals 26 → 10, Recreation 26 → 13. Citywide unused
leisure service fell from 94.7% to 88.0%. The whole run was at simulation
speed 4, and it was stopped at 40 minutes while the count was still dropping
about an icon a minute — 23 is where the test ended, not where the city
settles.

Leisure is slower by nature, not by choice. A leisure venue's unused service
only falls when citizens actually visit it, so a backlog built up over a
city's lifetime has to be consumed rather than corrected. NCF raises the
share of citizens who seek leisure and steers them toward the fullest
venues, but it will not clear an icon that real customers have not earned.

An earlier build of the same fix, left running on this city, reached 4 icons
in 173 minutes. Measured on the same city at the same speed, that build
needed about 104 minutes to reach 23 icons where this one needs 40. Compared
only over the stretch both builds ran at speed 4, this build is roughly 1.3
to 1.7 times faster, and the gap widens as the run goes on.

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
