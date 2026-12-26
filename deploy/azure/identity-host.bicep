targetScope = 'resourceGroup'

param location string = resourceGroup().location
param environmentName string = 'nuplane-staging'
param sqlHost string
@secure()
param databasePassword string
@secure()
param bootstrapAdminPassword string

resource environment 'Microsoft.App/managedEnvironments@2025-01-01' = {
  name: environmentName
  location: location
  properties: {}
}

var appName = '${environmentName}-identity'
resource identity 'Microsoft.App/containerApps@2025-01-01' = {
  name: appName
  location: location
  properties: {
    managedEnvironmentId: environment.id
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: { external: true, targetPort: 8080, transport: 'auto', allowInsecure: false }
      secrets: [
        { name: 'keycloak-database', value: databasePassword }
        { name: 'bootstrap-admin', value: bootstrapAdminPassword }
      ]
    }
    template: {
      scale: { minReplicas: 1, maxReplicas: 1 }
      containers: [{
        name: 'keycloak'
        image: 'quay.io/keycloak/keycloak:26.8.4'
        args: ['start']
        resources: { cpu: 1, memory: '2Gi' }
        env: [
          { name: 'KC_HTTP_ENABLED', value: 'true' }
          { name: 'KC_PROXY_HEADERS', value: 'xforwarded' }
          { name: 'KC_HOSTNAME', value: 'https://${appName}.${environment.properties.defaultDomain}' }
          { name: 'KC_DB', value: 'mssql' }
          { name: 'KC_DB_URL', value: 'jdbc:sqlserver://${sqlHost}:1433;databaseName=keycloak;encrypt=true;trustServerCertificate=false;loginTimeout=30;' }
          { name: 'KC_DB_USERNAME', value: 'nuplane_keycloak' }
          { name: 'KC_DB_PASSWORD', secretRef: 'keycloak-database' }
          { name: 'KC_TRANSACTION_XA_ENABLED', value: 'false' }
          { name: 'KC_CACHE', value: 'local' }
          { name: 'KC_BOOTSTRAP_ADMIN_USERNAME', value: 'nuplane-bootstrap' }
          { name: 'KC_BOOTSTRAP_ADMIN_PASSWORD', secretRef: 'bootstrap-admin' }
        ]
      }]
    }
  }
}

output identityUrl string = 'https://${identity.properties.configuration.ingress.fqdn}'
