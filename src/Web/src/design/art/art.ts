import worldWorkshop from './world/workshop.svg'
import worldSecondWorkshop from './world/secondWorkshop.svg'
import worldSupply from './world/supply.svg'
import worldArchive from './world/archive.svg'
import worldRunner from './world/runner.svg'
import worldYard from './world/yard.svg'
import worldBerth from './world/berth.svg'
import worldContainer from './world/container.svg'
import worldParcel from './world/parcel.svg'
import worldCat from './world/cat.svg'
import worldOlive from './world/olive.svg'
import worldCypress from './world/cypress.svg'
import worldFlowers from './world/flowers.svg'
import worldLantern from './world/lantern.svg'
import worldBollard from './world/bollard.svg'
import worldBench from './world/bench.svg'
import worldFountain from './world/fountain.svg'
import worldBoat from './world/boat.svg'
import worldWall from './world/wall.svg'
import worldStairs from './world/stairs.svg'
import worldPier from './world/pier.svg'
import worldBridge from './world/bridge.svg'
import worldHouse from './world/house.svg'
import worldBeaconAmber from './world/beaconAmber.svg'
import compactPackage from './entity/packageSmall.svg'
import compactBaseImage from './entity/baseImageSmall.svg'
import illustratedDatabase from './entity/databaseLarge.svg'
import iconPackage from './entity/package.svg'
import iconBaseImage from './entity/baseImage.svg'
import iconFeed from './entity/feed.svg'
import iconRegistry from './entity/registry.svg'
import iconProject from './entity/project.svg'
import iconManifest from './entity/manifest.svg'
import iconBuild from './entity/build.svg'
import iconVerification from './entity/verification.svg'
import iconCandidate from './entity/candidate.svg'
import iconPublished from './entity/published.svg'
import iconRelease from './entity/release.svg'
import iconDeployment from './entity/deployment.svg'
import iconRevision from './entity/revision.svg'
import iconRuntime from './entity/runtime.svg'
import iconEndpoint from './entity/endpoint.svg'
import iconOperation from './entity/operation.svg'
import iconUser from './entity/user.svg'
import iconTeam from './entity/team.svg'
import iconOrganization from './entity/organization.svg'
import iconWorkspace from './entity/workspace.svg'
import iconEnvironment from './entity/environment.svg'
import iconTarget from './entity/target.svg'
import iconRunner from './entity/runner.svg'
import iconDatabase from './entity/database.svg'
import iconStorage from './entity/storage.svg'
import iconConnection from './entity/connection.svg'
import iconStack from './entity/stack.svg'
import iconBlueprint from './entity/blueprint.svg'
import iconWeb from './entity/web.svg'
import iconWorker from './entity/worker.svg'
import iconPostgres from './entity/postgres.svg'
import iconDocument from './entity/document.svg'
import iconBroker from './entity/broker.svg'
import iconMqtt from './entity/mqtt.svg'
import iconCache from './entity/cache.svg'
import iconContainer from './entity/container.svg'
import textureGrass from './material/grass.svg'
import texturePaving from './material/paving.svg'
import textureWater from './material/water.svg'
import textureQuayStone from './material/quayStone.svg'

export type ArtPoint = readonly [x: number, y: number]
export type ArtBounds = readonly [x: number, y: number, width: number, height: number]
type WorldRole = 'facility' | 'cargo' | 'ambient' | 'construction' | 'overlay'

// Ground anchors and attachment points are normalized within the SVG view box.
// Footprints are authored grid allocations in logical cells, independent of rendering size.
function prefab(
  src: string, width: number, height: number, anchor: ArtPoint, footprint: ArtPoint,
  role: WorldRole, connections: Readonly<Record<string, ArtPoint>> = {},
) {
  return {
    src, width, height, anchor, footprint, role,
    elevation: 0, facing: 'authored' as const, depthAnchor: anchor, connections,
    // Depth is x + y in logical grid cells, measured from the registered ground center.
    depthRange: [-(footprint[0] + footprint[1]) / 2, (footprint[0] + footprint[1]) / 2] as const,
    referenceWidth: Math.round(32 * (footprint[0] + footprint[1])),
  }
}

// The rail requests 28px and shrinks to 22px on mobile. Use the same simple silhouette at both sizes.
function icon(src: string, { compact = src, illustration = src }: { compact?: string; illustration?: string } = {}) {
  return { src, atSize: (size: number) => size <= 28 ? compact : size >= 44 ? illustration : src }
}

function texture(src: string, width: number, height: number) {
  return { src, width, height, repeat: true as const }
}

export const berthRig = {
  seat: [0.503, 0.654] as ArtPoint,
  containerWidth: 0.38,
  socket: [0.72, 0.423] as ArtPoint,
  containerPlug: [0.96, 0.67] as ArtPoint,
  beacon: [0.855, 0.272] as ArtPoint,
  beaconBounds: [399 / 490, 64 / 319, 43 / 490, 55 / 319] as ArtBounds,
} as const

export const worldArt = {
  workshop: prefab(worldWorkshop, 454, 325, [0.49, 0.81], [4, 3], 'facility', { street: [0.54, 0.93] }),
  secondWorkshop: prefab(worldSecondWorkshop, 502, 335, [0.5, 0.81], [4, 3], 'facility', { street: [0.59, 0.89] }),
  supply: prefab(worldSupply, 476, 339, [0.5, 0.81], [4, 3], 'facility', { street: [0.68, 0.83] }),
  archive: prefab(worldArchive, 512, 345, [0.5, 0.83], [4, 3], 'facility', { street: [0.46, 0.89] }),
  runner: prefab(worldRunner, 409, 356, [0.51, 0.83], [3, 3], 'facility', { street: [0.58, 0.88] }),
  yard: prefab(worldYard, 494, 309, [0.5, 0.77], [4, 3], 'facility', { street: [0.54, 0.91] }),
  berth: prefab(worldBerth, 490, 319, [0.49, 0.73], [3, 3], 'facility', { street: [0.45, 0.95], seat: berthRig.seat, socket: berthRig.socket, beacon: berthRig.beacon }),
  container: prefab(worldContainer, 310, 249, [0.49, 0.76], [2, 1], 'cargo', { plug: berthRig.containerPlug }),
  parcel: prefab(worldParcel, 226, 196, [0.5, 0.77], [1, 1], 'cargo'),
  cat: prefab(worldCat, 176, 116, [0.5, 0.83], [0.4, 0.4], 'ambient'),
  olive: prefab(worldOlive, 308, 215, [0.48, 0.93], [1, 1], 'ambient'),
  cypress: prefab(worldCypress, 97, 228, [0.51, 0.95], [0.6, 0.6], 'ambient'),
  flowers: prefab(worldFlowers, 305, 216, [0.5, 0.95], [1, 1], 'ambient'),
  lantern: prefab(worldLantern, 204, 194, [0.16, 0.91], [0.3, 0.3], 'ambient', { mount: [0.16, 0.55] }),
  bollard: prefab(worldBollard, 225, 171, [0.24, 0.8], [0.5, 0.5], 'ambient', { rope: [0.81, 0.85] }),
  bench: prefab(worldBench, 286, 202, [0.48, 0.75], [1.3, 0.6], 'ambient'),
  fountain: prefab(worldFountain, 280, 217, [0.5, 0.74], [2, 2], 'ambient'),
  boat: prefab(worldBoat, 311, 213, [0.51, 0.86], [2, 1], 'ambient', { mooring: [0.1, 0.72] }),
  wall: prefab(worldWall, 308, 230, [0.49, 0.66], [2, 0.45], 'construction', { near: [0.08, 0.91], far: [0.91, 0.48] }),
  stairs: prefab(worldStairs, 314, 229, [0.49, 0.7], [2, 2], 'construction', { lower: [0.27, 0.85], upper: [0.68, 0.18] }),
  pier: prefab(worldPier, 360, 233, [0.49, 0.64], [3, 1], 'construction', { near: [0.18, 0.55], far: [0.81, 0.21] }),
  bridge: prefab(worldBridge, 381, 221, [0.5, 0.81], [3, 1], 'construction', { near: [0.16, 0.79], far: [0.86, 0.35] }),
  house: prefab(worldHouse, 95, 72, [0.52, 0.83], [1, 1], 'ambient', { door: [0.40, 0.81] }),
  beaconAmber: prefab(worldBeaconAmber, 43, 55, [0.5, 0.53], [0, 0], 'overlay'),
} as const

export const entityArt = {
  package: icon(iconPackage, { compact: compactPackage }),
  baseImage: icon(iconBaseImage, { compact: compactBaseImage }),
  feed: icon(iconFeed),
  registry: icon(iconRegistry),
  project: icon(iconProject),
  manifest: icon(iconManifest),
  build: icon(iconBuild),
  verification: icon(iconVerification),
  candidate: icon(iconCandidate),
  published: icon(iconPublished),
  release: icon(iconRelease),
  deployment: icon(iconDeployment, { illustration: worldBoat }),
  revision: icon(iconRevision),
  runtime: icon(iconRuntime),
  endpoint: icon(iconEndpoint),
  operation: icon(iconOperation),
  user: icon(iconUser),
  team: icon(iconTeam),
  organization: icon(iconOrganization),
  workspace: icon(iconWorkspace),
  environment: icon(iconEnvironment),
  target: icon(iconTarget),
  runner: icon(iconRunner),
  database: icon(iconDatabase, { illustration: illustratedDatabase }),
  storage: icon(iconStorage),
  connection: icon(iconConnection),
  stack: icon(iconStack),
  blueprint: icon(iconBlueprint),
  web: icon(iconWeb),
  worker: icon(iconWorker),
  postgres: icon(iconPostgres),
  document: icon(iconDocument),
  broker: icon(iconBroker),
  mqtt: icon(iconMqtt),
  cache: icon(iconCache),
  container: icon(iconContainer),
} as const

export const materials = {
  grass: texture(textureGrass, 128, 128),
  paving: texture(texturePaving, 128, 128),
  water: texture(textureWater, 160, 160),
  quayStone: texture(textureQuayStone, 128, 64),
} as const

export type WorldArtKey = keyof typeof worldArt
export type EntityArtKey = keyof typeof entityArt
export type MaterialArtKey = keyof typeof materials
