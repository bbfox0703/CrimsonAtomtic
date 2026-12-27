# World map: how the picture is made

Tools → World Map draws its basemap from the installed game (`GameMapBuilder`).
All paths below are in the game's archives. Checked on 2.07.03.

## Layers (known)

- Group `0012`, `ui/texture/image/worldmap/cd_worldmap_{layer}_sdf_51200x51200_{x}_{y}.dds`, `x` and
  `y` from 0 to 24: `x` grows to the east, `y` to the south. Uncompressed 8-bit distance fields of
  512² (0.5 is the edge, higher is inside). A tile without an edge ships as 8×8.
- Drawn: `land`, `land_2` (high ground, lighter than the rest), `mountain`, `road`, `road_wagon`.
  Present and not drawn: `abyss_hex`, `abyss_road`.
- **Do not mix in the single-file layers** (`cd_worldmap_blur_height.dds`,
  `cd_worldmap_road_sdf_32768x32768.dds`): each covers another extent of the world, so they never line up.
- A DLC ships no layer tiles. The islands of `dlc_01` are in the base game's.

## Transform (measured)

2.4 world units per texel, west edge X = −19456, north edge Z = 8192, 12800 texels square
(`WorldMapAffine.Game`). Measured by laying the 13,315 points of the vector road file
`gamedata/road/rootlevel/main/fielddefault.road` over the road layer: 97.1% fall on a road at this
scale, about 64% at 2.39 or 2.41. The best fit was X −19458.7 and Z 8193.8; the edges are that,
rounded to whole multiples of 1024.

A picture the user picks is still projected with `WorldMapAffine.Canonical`, the fit for the
5178×5240 web map.

## Places (known)

- `uimaptextureinfo` (group `0008`), rows of 174 bytes: style hash at 39, image hash at 51 (both
  stringinfo), X / Y / Z as `f32` at 135 / 139 / 143. Longer rows have no fixed place.
- `dlc_01` has its own table. It repeats most base rows by name, under other keys, and adds the
  places on the islands and in the south sea. Rows are therefore merged by **name**.
- Sizes and anchors come from the map screen's `ui/xml/gamemain/template/worldmapicon.css`, where one
  CSS pixel is one texel. Images are in `ui/texture/image/knowledgeimage` and `…/worldmapregiontitle`.
- The region titles are pictures and exist in English only.
- About 20 rows name an image the game does not ship; they are skipped.

## Zooming in

The cached picture is an overview at half the layers' size. From 0.75 screen pixels per texel up,
`GameMapRenderer` draws what the window shows, plus a fifth on each side, straight from the layers and
lays it over the overview (`WorldMapViewModel.Detail.cs`). Edges are recomputed from the distance
fields, so they stay sharp up to the largest zoom of 12 pixels per texel. A change of zoom drops a
drawing that is not finished; a drag lets it finish. About 80 MB of layer tiles stay in memory while
the window is open.

Town plans and stronghold icons are ordinary pictures and get softer close up. A picked picture has
no such detail: it stops at two screen pixels per pixel.

## Not from the game's data

The ground, stroke, path, road and sea colours were measured: a 2.07.03 screenshot around the Greymane
Camp was laid over the layers (correlation 0.94) and its colour read per field value. That also put
every edge at 0.5, the mountain strokes' a little lower. The title colours are matched by eye. The
camp is drawn at its first level: the picture is shared by all saves. The size of the stronghold icons
and the smallest title size are chosen for reading, not taken from the game.
