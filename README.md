
# Endless Horizon

<img width="640" height="360" alt="preview1" src="https://github.com/user-attachments/assets/9f80f088-1b0e-4d69-9cb3-119067f68f87" />

**One day, I built a castle. It was a beautiful castle... until I realized I'd built it way too close to the map border.**

Ever built a beautiful colony, only to realize that the world just... ends at the edge of your map? With nothing but a gray void beyond it?

Well, not anymore! (Say goodbye to your borders!)

**Endless Horizon** extends the landscape beyond your map borders, making your colony feel like it's part of a much larger world.

Forests, mountains, rivers, coastlines, and vegetation continue beyond the playable area, gradually fading into the distance. (Just like those old RTS games)

And the best part? **It's all visual. *chuckles***

No extra playable cells, no additional pawns, and no massive maps eating away at your TPS. Hurray!!!

Just more world to look at! (And your sieges might look a lot cooler, too.)

## What does it do?

- **Extended terrain:** Mountains, forests, rocks, and other natural terrain continue beyond the map.
- **Rivers and coastlines:** Rivers keep flowing, with natural bends, branching deltas, and varying water depths. Coastlines extend too!
- **Vegetation:** Trees, plants, rocks, and other natural details use your game's existing textures and materials, including supported modded assets.
- **Dynamic environment:** Day/night lighting, seasonal vegetation, snow, and weather effects are reflected in the extended landscape.
- **Fog and clouds:** The distant landscape gradually disappears into fog instead of ending at another ugly border. The fog takes on the sky's colour during weather and events like a blizzard, toxic fallout or volcanic winter.
- **Customizable:** Adjust draw distance, vegetation, fog (including its colour), clouds, lighting, snow, water-depth effects, and the map border's colour and opacity to your liking.
- **Map generation:** The land outside follows your map's own generation: vanilla tile mutators (coasts, lakes, mountains, valleys, basins, cliffs, archipelagos, atolls, dunes, wetlands, mixed biomes), caves, river deltas, confluences, river islands, headwaters and hot springs.
- **Horizon Painter (experimental, off by default):** Continue your own roads past the map's edge. Turn it on in the mod settings, then use the button at the bottom right of the map view.

Special maps such as underground, space, and pocket maps are excluded.

## How does it work?

Endless Horizon tries to reconstruct the surrounding terrain using the original map's generation data.

This also applies to rivers, coastlines, mountains, and vegetation.

Everything outside the border is purely visual. You can't walk there, build there, or send your pawns exploring. (Caravans still leave through the original map border!)

The extended landscape is cached and only updated when necessary, such as when terrain near the map edge changes or when seasons change.

## Performance

I made this mod because I didn't want to expand my actual map beyond 350×350 and destroy my TPS.

(It only took me 9,000+ hours of RimWorld to finally come up with this solution. lol)

I've tested it with vanilla RimWorld and my 500+ mod setup, and honestly, I could barely notice any performance difference.

In the 1.0.0.9 tests, Endless Horizon added 0.1 ms per frame or less while looking inside the map, and at most about 0.4 ms when zoomed fully out at a map corner in deep winter, where most of the screen is outside the map. At 60 FPS, 0.4 ms is about 1.4 FPS. TPS showed no consistent difference: Endless Horizon does no work on game ticks.

Full results and the test setup: [Performance report (1.0.0.9)](https://docs.google.com/document/d/13teFovrnEbaNAlRmpCX0-Dk9Uwgla8nP/edit?usp=sharing)

Both edge fog and outside snow rendering are handled by the GPU, and the extended landscape is cached to minimize rendering overhead.

Your results may vary depending on your hardware and mod setup, but if you need better FPS, try reducing the draw distance or disabling outside vegetation first.

## Can I add it to an existing save?

**Yes! (Mostly.)**

## Can I remove it from an existing save?

**Yes, you can!**

If you used Horizon Painter, the roads you drew outside are dropped when you save the game without Endless Horizon. Nothing else is kept in your save.

## Known Issues

Some multi-level map mods not listed under Compatibility may have rendering issues.

## Compatibility

**Requires RimWorld 1.7 and Harmony.**

### How built-in support works

- Built-in support turns itself on when the mod is active and its code looks as expected. If an update of that mod changes what Endless Horizon relies on, that support stays off instead of breaking your game.
- You can see each one's state in **Mod Settings → Endless Horizon → Compatibility**. Hover a line for the reason.
- Supported does not mean every effect of that mod continues outside the map. The limits are listed with each mod.

### Built-in support

- **RimWorld: Waves** — Waves' ocean continues past the map's edge, so waves cross the edge seamlessly.
- **RimWorld: Living Waters** — rivers, lakes, marshes, cave pools and springs continue outside in Living Waters' look, including river rocks, ripples and riffles.
- **Quiet Wonders** — these continue outside: cloud shadows, fog banks, rain splashes and ripples, snowflakes, water mist, glow tides, moon paths, marsh wisps, river flotsam, blowing snow and sand, butterflies and bees, fireflies, dragonflies, frogs, leaping fish, and ground frost on cold mornings.
  Not outside: "after snow", grasshoppers and startled birds (they need real trees or pawns).
- **Weather Reimagined** — its weather overlay continues outside, including rain and snow over outside mountains with its default settings.
- **Realistic Rain** — wet ground, puddles (including toxic, blood and ice colours), raindrop rings and splashes continue outside.
  Not outside: snow patches and puddle reflections. Roads drawn with Horizon Painter don't get wet yet (planned for 1.0.1).
- **Scattered Stones** — chunks beyond the map keep their scattered look and rubble, and outside cliffs get the same rubble along their edges.
- **Smooth Terrain** — blended terrain is recognized when generating the surroundings, and in Meshing mode the landscape beyond is smoothed to match the map.
- **As above, So below II** (experimental) — the land outside is drawn around the ground level and around the floors above it; Endless Horizon works out the upper floors from AASB2's own rules. Underground floors show nothing outside.
  Known limits: Living Waters rivers and lakes stop at the map's edge on these maps, some Quiet Wonders effects may be missing on upper floors, and a grey edge can show north and south past the fog.
- **Surveillance Shift** — in limited awareness mode, the outside is covered with grey fog that looks like SS's own. Everything SS gives sight to clears it, and places you have seen stay translucent. Works on As above, So below II maps too.
- **Realistic Water** — on maps without water, the water outside no longer shows as a flat dark box. On normal maps, rivers outside get RW's banks (wet soil, gravel, stone).

### Also works

- **Better Mountains** — mountains outside continue in BM's graphics, also after closing BM's settings.
- **ReGrowth 2** — modded rock graphics and variants are used outside, including rocks under fog of war.
- **Fog Color Changer** — the fog of war outside follows your map's fog colour.
- **Clouds (Brrainz)** and **[Og] Immersive Filter** — mountain shapes and straight lines no longer show through the edge fog.
- **Camera and zoom mods** — Endless Horizon does not change camera movement or zoom limits.

### Is it CE compatible??

Sire! Some bastard just shouted "CE compatible?" again!

He's been dealt with. One. Plasteel. Arrow.

TL;DR: Yes. It's a graphics mod. Why wouldn't it be?
*I'm actually a CE addict myself*

### Modded terrain and map generators

Other modded terrain and vegetation may also work automatically, depending on how they're implemented. They are used outside when they can be found on your map. If a mod changes map generation in a way Endless Horizon can't reproduce, the land outside falls back to a mirror of the map's edge.

Multi-level map mods other than As above, So below II may have rendering issues.

## For Mod Developers

Since 1.0.0.4, Endless Horizon has a public compatibility API (v1, frozen) for reading the land outside the map, adding your own layers, and replacing visual effects. The built-in support above uses the same API. See [API.md](API.md).

## AI Assistance Disclosure

The original concept, design, and architecture are my own. AI tools were used to assist with parts of the coding and implementation process. Every release is personally reviewed, tested, and debugged by me before publication.

Preview and images are 100% humanslop by me.

## Bug Reports & Feedback

**If you encounter a bug or incompatibility, please report it through the [GitHub Issues page](https://github.com/jongshh/Endless-Horizon/issues) or our [Discord server](https://discord.gg/QHaDKkksJ3).**

Please include a diagnostics report when reporting an issue.

To generate one:

1. Load the save where the issue occurs.
2. Press **Mod Settings → Endless Horizon → Copy diagnostics**.
3. The diagnostics report will be automatically copied to your clipboard.
4. Paste it into your bug report, along with a brief description of the problem and, if possible, a screenshot.

**Issues not reported through the methods above may not receive quick support.**

## Support My Work

If you enjoy Endless Horizon and would like to support my modding projects, you can buy me a coffee!

[Support me on Ko-fi](https://ko-fi.com/jongsh)

Thank you for your support! ❤️

## License

From 1.0.0.9, Endless Horizon is **All Rights Reserved**. The source code stays public here so you can read it.

| Use | Terms |
|---|---|
| Free download and play | Allowed |
| Using the public compatibility API | Allowed |
| Using the code examples in [API.md](API.md) | Allowed |
| Making an independent translation mod | Allowed |
| Reusing the core code or assets | Needs prior permission |
| Redistributing a modified version | Needs prior permission |
| Porting the code to another project | Needs prior permission |
| Using versions up to 1.0.0.8 (MIT) | The MIT terms still apply |

An independent translation mod is a separate mod that only holds your translations and needs Endless Horizon installed.

The full text is in [LICENSE](LICENSE).
