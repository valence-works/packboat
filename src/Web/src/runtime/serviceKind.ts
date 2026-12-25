import type { Draft } from './application'
import type { Descriptor } from './Guidance'

export type ServiceKind = 'web'|'worker'|'postgres'|'document'|'database'|'broker'|'mqtt'|'cache'|'container'

const protocols:[RegExp,ServiceKind][] = [
  [/postgres/i,'postgres'],[/mongo/i,'document'],[/mqtt/i,'mqtt'],[/amqp|rabbit|kafka|nats/i,'broker'],
  [/redis|resp\d|valkey|memcache/i,'cache'],[/sql|maria/i,'database'],
]
// Match whole image names, so postgres-exporter doesn't pass for a database.
const images = new Map(Object.entries<ServiceKind>({
  postgres:'postgres',postgis:'postgres',mongo:'document',mysql:'database',mariadb:'database',redis:'cache',valkey:'cache',
  memcached:'cache',rabbitmq:'broker',nats:'broker',kafka:'broker','eclipse-mosquitto':'mqtt',mosquitto:'mqtt',emqx:'mqtt',
  nginx:'web',httpd:'web',caddy:'web',
}))
const byProtocol = (text:string) => protocols.find(([pattern])=>pattern.test(text))?.[1]

export function descriptorKind(d:Descriptor):ServiceKind {
  const offers = [d.resource ?? '',...d.offers.map(o=>o.protocol)].join(' ')
  return byProtocol(offers) ?? (d.resource ? 'database' : d.httpPort || /http/i.test(offers) ? 'web' : d.needs.length ? 'worker' : 'container')
}
export function resourceKind(kind:string):ServiceKind {return byProtocol(kind) ?? 'database'}
export function imageKind(image:string, http:boolean):ServiceKind {
  return images.get((image.split('/').pop() ?? '').split(/[:@]/)[0].toLowerCase()) ?? (http ? 'web' : 'container')
}
export function draftKind(row:Draft, description?:Descriptor):ServiceKind {
  return row.resourceKind ? resourceKind(row.resourceKind) : description ? descriptorKind(description) : imageKind(row.image,row.endpoint==='http')
}

const groups = {
  data:['postgres','document','database','cache'],messages:['broker','mqtt'],apps:['web','worker','container'],
} satisfies Record<string,ServiceKind[]>
export type ServiceGroup = keyof typeof groups
export const groupOf = (kind:ServiceKind) => (Object.keys(groups) as ServiceGroup[]).find(g=>(groups[g] as ServiceKind[]).includes(kind))!

// What flows along a connection to a service of this kind.
export function linkLabel(kind:ServiceKind) {
  return kind==='cache' ? 'cache' : kind==='web' ? 'web' : kind==='worker' || kind==='container' ? 'connection' : groupOf(kind)==='data' ? 'database' : 'messages'
}
