# RavenLocate

> **Testing Notice:** RavenLocate is currently **in active testing**. While it is intended to work and has had initial compile and fresh-install checks, it has not yet been exhaustively tested across all biomes, modded prefabs, or edge cases. Please report any bugs, edge cases, or feature requests on [GitHub Issues](https://github.com/MyrkForge/RavenLocate/issues).

A single-purpose, client-side **Valheim** mod under **MyrkForge** that replaces legacy **Lookout** with temporary map pins for nearby POIs and resources within a walking radius (default `50m`).

## Features

- **Temporary Walking-Radius Pins:** Marks nearby POIs and resources on the map without saving them (`Save = false`) or sharing them on the cartography table.
- **Fog-of-War & Visibility Gating:** Respects explored map areas (`Minimap.IsExplored`), range hysteresis/miss grace to cut edge flicker, and environment/weather/darkness range scaling.
- **Touch-to-Unlock & Visited Dungeons:** Tracks discovered POI/resource types and optionally marks dungeon entrances you have stepped inside (`y >= 3500f`).
- **Shared MyrkForge Pause Menu Tab:** Integrates with the shared pause menu (`RavenLocate` tab) with top radio filters, sub-category master toggles, and mouse + controller navigation.
- **Coexistence & Modded Opt-Ins:** Keeps seagulls opt-in (`TrackSeagullsByDefault = false`) to avoid overlapping **RavenRadar**, and supports config-driven allowlists/prefixes (`ExtraLocationPrefabs`, `ExtraResourcePrefixes`) for modded content.

## Installation

1. Install **BepInEx Pack for Valheim** (`denikson-BepInExPack_Valheim-5.4.2202`).
2. Place `RavenLocate.dll` into `BepInEx/plugins/RavenLocate/`.
3. Launch once to generate `BepInEx/config/myrkforge.ravenlocate.cfg` (or `RavenLocate/` caches) and tune ranges, categories, and discovery options.

## Source Code & Issue Tracker

- **Source Repository:** [github.com/MyrkForge/RavenLocate](https://github.com/MyrkForge/RavenLocate)
- **Bug Reports & Feature Requests:** [github.com/MyrkForge/RavenLocate/issues](https://github.com/MyrkForge/RavenLocate/issues)

## AI Development Disclosure

Portions of code, build/release scripts, and documentation for RavenLocate were drafted with AI assistance and reviewed, adapted, and tested by the maintainer.
