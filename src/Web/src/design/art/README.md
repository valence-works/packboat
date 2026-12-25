# Packboat artwork

[art.ts](art.ts) registers the cel-shaded harbor artwork. Use [EntityIcon](../Primitives.tsx) with a visible label. The illustrations are decorative. Preserve the resource name, status text, keyboard target and focus ring when changing artwork.

- **Entity icons** use a 24-unit view box, dark outlines and flat highlights. The package and base image use simplified silhouettes through 28 px, including the rail that shrinks to 22 px on mobile. Deployment and database switch to full illustrations at 44 px. Other icons keep the same shapes at every size. Web, worker, PostgreSQL, document, broker, MQTT, cache and container show what a service in an application is. [serviceKind.ts](../../runtime/serviceKind.ts) picks one.
- **Harbor scenery** uses the original ground coordinates. Width and height describe the registered frame. The anchor, footprint, street connections and depth are independent of screen size. The four material patterns repeat on the projected terrain.
- **Berth cargo** is a separate layer. The hook carries a suspended crate while pulling. Only a confirmed running container gets the connected cable. A stale reading can retain the crate without signaling that it is running. The beacon and socket align with the 490 × 319 station.
- **Health effects** use the recorded or observed state from the calling view. [HealthSignal](../HealthSignals.tsx) draws smoke for a degraded dependency and fire for a direct failure. The motion control and the system reduced-motion preference leave static cues and labels visible.

Run `node tests/harbor-art.mjs` from the repository root with Web dependencies and Chromium installed. Inspect [the review sheet](../../../../../docs/reviews/cel-shaded-harbor/artwork.png) for small-icon legibility, light and dark contrast, attachment points and transitions. [Review steps and evidence](../../../../../docs/reviews/cel-shaded-harbor/README.md).
