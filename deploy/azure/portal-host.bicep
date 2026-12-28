targetScope = 'resourceGroup'

param location string = resourceGroup().location
param environmentName string = 'nuplane-staging'
param registryName string
param portalImage string
param workerImage string
param workerCpu string = '0.75'
param workerMemory string = '1.5Gi'
param portalIdentityName string = 'nuplane-portal'
param workerIdentityName string = 'nuplane-build-worker'
param publisherIdentityName string = 'nuplane-image-publisher'
param blobServiceEndpoint string
param batchEndpoint string
param runnerBundlePrefix string
param runnerArchiveSha256 string
param batchVmSize string = 'Standard_D4ds_v5'
param batchWaitForPlanPoolRelease bool = false
param identityAuthority string
param identityClientId string = 'nuplane-portal'
param operatorSubject string
param feedServiceIndex string
param feedContentHosts array = []
param feedUsesBlobIdentity bool = false
param invitationSmtpSender string = ''
param invitationSmtpHost string = 'smtp.azurecomm.net'
param invitationSmtpUsername string = ''
@secure()
param invitationSmtpPassword string = ''
@description('Needed when people sign in with Keycloak. Without it nobody makes accounts, and people get an invitation that they cannot use.')
@secure()
param invitationKeycloakSecret string = ''
@secure()
param portalDatabase string
@secure()
param workerDatabase string
@secure()
param identityClientSecret string
@secure()
param feedReadToken string = ''
@secure()
param workspaceCredentialKey string = ''

resource registry 'Microsoft.ContainerRegistry/registries@2025-11-01' existing = {
  name: registryName
}
resource portalIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2024-11-30' existing = {
  name: portalIdentityName
}
resource workerIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2024-11-30' existing = {
  name: workerIdentityName
}
resource publisherIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2024-11-30' existing = {
  name: publisherIdentityName
}
resource batch 'Microsoft.Batch/batchAccounts@2025-06-01' existing = {
  name: split(split(batchEndpoint, '://')[1], '.')[0]
}

var batchReader = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '11076f67-66f6-4be0-8f6b-f0609fd05cc9')
resource workerPoolReader 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (batchWaitForPlanPoolRelease) {
  scope: batch
  name: guid(batch.id, workerIdentity.id, batchReader)
  properties: {
    principalId: workerIdentity.properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: batchReader
  }
}

var registryReader = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', 'b93aa761-3e63-49ed-ac28-beffa264f7ac')
var workloadIdentityIds = [portalIdentity.id, workerIdentity.id]
var systemImageCondition = '@Resource[Microsoft.ContainerRegistry/registries/repositories:name] StringLike \'nuplane/system/*\''
var publishedImageCondition = '@Resource[Microsoft.ContainerRegistry/registries/repositories:name] StringLike \'nuplane/builds/*\''
resource imageReaders 'Microsoft.Authorization/roleAssignments@2022-04-01' = [for (identity, index) in workloadIdentityIds: {
  scope: registry
  name: guid(registry.id, identity, registryReader)
  properties: {
    principalId: index == 0 ? portalIdentity.properties.principalId : workerIdentity.properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: registryReader
    conditionVersion: '2.0'
    condition: index == 0 ? '(${systemImageCondition} OR ${publishedImageCondition})' : systemImageCondition
  }
}]

resource environment 'Microsoft.App/managedEnvironments@2025-01-01' existing = {
  name: environmentName
}

var common = [
  { name: 'ASPNETCORE_URLS', value: 'http://+:8080' }
  { name: 'Portal__Database', value: 'SqlServer' }
  { name: 'Azure__BlobServiceEndpoint', value: blobServiceEndpoint }
]
var contentHosts = [for (host, index) in feedContentHosts: {
  name: 'Feed__AllowedContentHosts__${index}'
  value: host
}]
var workspaceSecrets = empty(workspaceCredentialKey) ? [] : [{ name: 'workspace-key', value: workspaceCredentialKey }]
var workspaceKeyEnv = empty(workspaceCredentialKey) ? [] : [{ name: 'Workspace__CredentialKey', secretRef: 'workspace-key' }]
var invitationEmailEnabled = !empty(invitationSmtpSender) && !empty(invitationSmtpUsername) && !empty(invitationSmtpPassword)
// Only with Keycloak. Elsewhere people already have an account.
var invitationAccounts = invitationEmailEnabled && !empty(invitationKeycloakSecret)
var invitationSecrets = concat(invitationEmailEnabled ? [{ name: 'invitation-smtp', value: invitationSmtpPassword }] : [],
  invitationAccounts ? [{ name: 'invitation-keycloak', value: invitationKeycloakSecret }] : [])
var invitationEnv = concat(invitationEmailEnabled ? [
  { name: 'InvitationEmail__PortalOrigin', value: 'https://${environmentName}-portal.${environment.properties.defaultDomain}' }
  { name: 'InvitationEmail__Sender', value: invitationSmtpSender }
  { name: 'InvitationEmail__SmtpHost', value: invitationSmtpHost }
  { name: 'InvitationEmail__SmtpUsername', value: invitationSmtpUsername }
  { name: 'InvitationEmail__SmtpPassword', secretRef: 'invitation-smtp' }
] : [], invitationAccounts ? [
  { name: 'CShells__Shells__api__Features__Keycloak', value: 'true' }
  { name: 'InvitationEmail__KeycloakClientSecret', secretRef: 'invitation-keycloak' }
] : [])
resource portal 'Microsoft.App/containerApps@2025-01-01' = {
  name: '${environmentName}-portal'
  location: location
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${portalIdentity.id}': {} }
  }
  properties: {
    managedEnvironmentId: environment.id
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: { external: true, targetPort: 8080, transport: 'auto', allowInsecure: false }
      registries: [{ server: registry.properties.loginServer, identity: portalIdentity.id }]
      secrets: concat([
        { name: 'database', value: portalDatabase }
        { name: 'identity', value: identityClientSecret }
      ], empty(feedReadToken) ? [] : [{ name: 'feed', value: feedReadToken }], workspaceSecrets, invitationSecrets)
    }
    template: {
      scale: { minReplicas: 1, maxReplicas: 1 }
      containers: [{
        name: 'portal'
        image: portalImage
        resources: { cpu: json('0.5'), memory: '1Gi' }
        probes: [{ type: 'Startup', tcpSocket: { port: 8080 }, periodSeconds: 5, failureThreshold: 120 }]
        env: concat(common, [
          { name: 'ASPNETCORE_FORWARDEDHEADERS_ENABLED', value: 'true' }
          { name: 'ConnectionStrings__Portal', secretRef: 'database' }
          { name: 'Identity__ClientSecret', secretRef: 'identity' }
          { name: 'Identity__Authority', value: identityAuthority }
          { name: 'Identity__ClientId', value: identityClientId }
          { name: 'Identity__OperatorSubjects__0', value: operatorSubject }
          { name: 'Azure__IdentityClientId', value: portalIdentity.properties.clientId }
          { name: 'Azure__RegistryHost', value: registry.properties.loginServer }
          { name: 'Azure__TenantId', value: tenant().tenantId }
          { name: 'Feed__ServiceIndex', value: feedServiceIndex }
          { name: 'Feed__UseBlobIdentity', value: string(feedUsesBlobIdentity) }
          { name: 'Portal__Platform', value: 'linux/amd64' }
          { name: 'Workspace__AzureRegistries', value: string(!empty(workspaceCredentialKey)) }
        ], empty(feedReadToken) ? [] : [{ name: 'Feed__ReadToken', secretRef: 'feed' }], contentHosts, workspaceKeyEnv, invitationEnv)
      }]
    }
  }
  dependsOn: [imageReaders]
}
resource worker 'Microsoft.App/containerApps@2025-01-01' = {
  name: '${environmentName}-worker'
  location: location
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${workerIdentity.id}': {}
      '${publisherIdentity.id}': {}
    }
  }
  properties: {
    managedEnvironmentId: environment.id
    configuration: {
      activeRevisionsMode: 'Single'
      registries: [{ server: registry.properties.loginServer, identity: workerIdentity.id }]
      secrets: concat([{ name: 'database', value: workerDatabase }], workspaceSecrets)
    }
    template: {
      scale: { minReplicas: 1, maxReplicas: 1 }
      containers: [{
        name: 'worker'
        image: workerImage
        resources: { cpu: json(workerCpu), memory: workerMemory }
        env: concat(common, [
          { name: 'ConnectionStrings__Portal', secretRef: 'database' }
          { name: 'Azure__IdentityClientId', value: workerIdentity.properties.clientId }
          { name: 'Azure__PublisherIdentityClientId', value: publisherIdentity.properties.clientId }
          { name: 'Azure__BatchEndpoint', value: batchEndpoint }
          { name: 'Runner__PortalEndpoint', value: 'https://${portal.properties.configuration.ingress.fqdn}/' }
          { name: 'Azure__BatchVmSize', value: batchVmSize }
          { name: 'Azure__WaitForPlanPoolRelease', value: string(batchWaitForPlanPoolRelease) }
          { name: 'Azure__RunnerBundlePrefix', value: runnerBundlePrefix }
          { name: 'Azure__RunnerArchiveSha256', value: runnerArchiveSha256 }
          { name: 'Azure__RegistryHost', value: registry.properties.loginServer }
          { name: 'Azure__TenantId', value: tenant().tenantId }
        ], workspaceKeyEnv)
      }]
    }
  }
  dependsOn: [imageReaders, workerPoolReader]
}

output portalUrl string = 'https://${portal.properties.configuration.ingress.fqdn}'
