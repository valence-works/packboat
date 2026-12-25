# Packboat artwork

[art.ts](art.ts) registers the cel-shaded harbor artwork. Use [EntityIcon](../Primitives.tsx) with a visible label. The illustrations are decorative. Preserve the resource name, status text, keyboard target and focus ring when changing artwork.

- **Entity icons** use a 24-unit view box, dark outlines and flat highlights. The package and base image use simplified silhouettes through 28 px, including the rail that shrinks to 22 px on mobile. Deployment and database switch to full illustrations at 44 px. Other icons keep the same shapes at every size. Web, worker, PostgreSQL, document, broker, MQTT, cache and container show what a service in an application is. [serviceKind.ts](../../runtime/serviceKind.ts) picks one.
- **Harbor scenery** uses the original ground coordinates. Width and height describe the registered frame. The anchor, footprint, street connections and depth are independent of screen size. The four material patterns repeat on the projected terrain.
- **Berth cargo** is a separate layer. The hook carries a suspended crate while pulling. Only a confirmed running container gets the connected cable. A stale reading can retain the crate without signaling that it is running. The beacon and socket align with the 490 × 319 station.
- **Health effects** use the recorded or observed state from the calling view. [HealthSignal](../HealthSignals.tsx) draws smoke for a degraded dependency and fire for a direct failure. The motion control and the system reduced-motion preference leave static cues and labels visible.

Run `node tests/harbor-art.mjs` from the repository root with Web dependencies and Chromium installed. Inspect [the review sheet](../../../../../docs/reviews/cel-shaded-harbor/artwork.png) for small-icon legibility, light and dark contrast, attachment points and transitions. [Review steps and evidence](../../../../../docs/reviews/cel-shaded-harbor/README.md).

## Original modular kit

The following records document the earlier owner-supplied raster kit. Its WebP cutouts and review sheets are retained as source references. The running app uses the SVGs. The [original manifest at f197a77](https://github.com/valence-works/packboat/blob/f197a77/src/Web/src/design/art/art.ts) records the source sheet names, crop bounds and registrations used in the original extraction.

## Extraction and review

The cutouts were identified as connected silhouettes against each sheet’s measured paper color. Border-connected paper was removed first. Enclosed apertures were then identified separately under gantries, between rails and through branches. Pale stone, the cat's fur, cardboard tape and white document highlights retain their opaque interiors. Selected shadows around compact illustrations carry translucent neutral pixels. The files retain the source raster dimensions, with WebP color compression and lossless alpha. The independent Berth lens uses the same registration as the source tower.

The materials use interior surface samples, rectified from their illustrated planes, with a narrow overlapping blend at the repeat boundaries. Original tile outlines and exposed side walls were excluded from the three top surfaces. Opposite decoded pixel rows and columns match exactly for all four textures.

| Review sheet | Purpose |
| --- | --- |
| [World silhouettes](review/world-contact.webp) | All 24 registered pieces against dark slate, turquoise and warm sand, including the independent lens. |
| [Actual icon sizes](review/entity-sizes.webp) | Every compact entity at 24, 40 and 72 px, with alternating light and dark surfaces. |
| [Terrain repetitions](review/material-repeat.webp) | Each swatch repeated horizontally and vertically at half scale. |
| [Berth registration](review/berth-registration.webp) | The same 490×319 station at native size, vacant and with a separately placed 310×249 crate, cable and lens. This is a geometric fit study. |

The decoded files were checked against the manifest and original sheet bounds. Each sprite contains transparent exterior and fully opaque art. The silhouettes, retained light details, apertures and cable endpoints were checked visually across these boards. The [art checkpoint](https://github.com/valence-works/packboat/issues/17) and [expandable districts work](https://github.com/valence-works/packboat/issues/24) cover review of the composed application and future orientations.

## Source identification

The original manifest recorded the original sheet stem and the upper-left pixel bounds of each selected source region as `[x, y, width, height]`. Material bounds include the edge-overlap samples. Source files can be identified by their SHA-256 digests.

| Source sheet | SHA-256 |
| --- | --- |
| `01-terrain.png` | `036eaa56ea7cb236a4b5402b7ec3413eb23ba25517592b4d855bb6d61d8f84c1` |
| `02-construction.png` | `876d94a9af71fe75f43fe1187db8ad36f05740a4b3b0abe50b61c14aeadd5c04` |
| `03-facilities.png` | `6b9b50d6c85156769febd6f93a2cecb01bcb4c73354a3d4270fc3d37d36e3c23` |
| `04-environmental-props.png` | `df4519e92cb096dbf05b67850a053cfad049c13781b18acfc3ba452d3af2e933` |
| `05-delivery-entities.png` | `8f963c9d2550c2a4699d6043f2a1d73c9931b84cc1069fdb58d737b7d7bf516e` |
| `06-platform-entities.png` | `84f0c247346d123f5bd23ce3432be6184abd212027e7c40e1d95b9c679cebc0a` |
