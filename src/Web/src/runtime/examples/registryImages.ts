import type { Variable } from '../application'
import type { ContainerService, RuntimeSources } from '../registryImage'

export type RegistryExample = {
  sourceId:string; name:string; repository:string; tag:string; endpoint:string; port:string; variables:Variable[]
  description:string; hint:string; alias?:string; volume?:string; mountPath?:string; user?:string
  connection?:string; hostVariable?:string; disabled?:boolean
}

// An editable starting point. Deployment uses the same generic image review as a blank form.
const database = {
  repository: 'library/mongo', tag: '8.0', name: 'MongoDB', port: '27017',
  volume: 'mongodb-data', mountPath: '/data/db', user: 'mongodb',
  variables: [
    { name: 'MONGO_INITDB_ROOT_USERNAME', value: 'admin', secret: false },
    { name: 'MONGO_INITDB_ROOT_PASSWORD', value: '', secret: true },
  ],
}

export function registryExamples(sources: RuntimeSources, running: ContainerService[]): RegistryExample[] {
  const examples: RegistryExample[] = []
  const hub = sources.sources.find(s => s.id === 'docker-hub' && s.registry === 'docker.io' && !s.namespace)
  const local = sources.sources.find(s => s.id === 'local')
  const mongo = running.find(s => s.image === 'docker.io/library/mongo')
  if (hub) examples.push({...database,sourceId:hub.id,endpoint:'tcp',
    description:'Try a database with persistent storage.',
    hint:'Set the MongoDB root password under Environment variables. Keep it for reconnecting to this volume.'})
  if (local && sources.localExample === 'harbor-notes') examples.push({
    sourceId:local.id, name:'Harbor Notes', alias:'notes', repository:local.namespace+'/harbor-notes', tag:'1.0',
    endpoint:'http', port:'8080', connection:mongo?.launchId, hostVariable:'MONGO_HOST', disabled:!mongo,
    variables:[{name:'MONGO_USER',value:'admin',secret:false},{name:'MONGO_PASSWORD',value:'',secret:true}],
    description:mongo ? 'Save notes in a running MongoDB service.' : 'Start a named MongoDB service to try Harbor Notes.',
    hint:'Enter the database username and password under Environment variables. Harbor Notes connects on port 27017.'
  })
  return examples
}
