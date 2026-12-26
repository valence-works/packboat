group=packboat
region=northeurope # only for a new group

set +H
(
set -e
subscription=$(az account show --query id --output tsv)
services='App ContainerRegistry ContainerService DBforPostgreSQL Insights KeyVault ManagedIdentity Network OperationalInsights Storage'
for name in $services; do az provider register --namespace Microsoft.$name --output none; done
[ "$(az group exists --name "$group")" = true ] || az group create --name "$group" --location "$region" --output none
scope=$(az group show --name "$group" --query id --output tsv)
login=$(az ad sp create-for-rbac --name packboat-{address}-"$group"-"${subscription:0:8}" --role Contributor --scopes "$scope" --years 1 --query '[tenant, appId, password]' --output tsv | tr '\n' ' ')
read -r tenant client secret <<< "$login"
# The login may only hand out these roles: read and write secrets in a Key Vault, and pull and push images.
roles='4633458b-17de-408a-b874-0445c86b69e6, b86a8fe4-44ce-4948-aee5-eccb2c155cd7, 7f951dda-4ed3-4680-a7ca-43fe172d538d, b93aa761-3e63-49ed-ac28-beffa264f7ac, 2a1e307c-b015-4ebd-883e-5b7698a07328'
az role assignment create --output none --assignee-object-id "$(az ad sp show --id "$client" --query id --output tsv)" --assignee-principal-type ServicePrincipal \
  --role 'Role Based Access Control Administrator' --scope "$scope" --condition-version 2.0 --condition \
  "((!(ActionMatches{'Microsoft.Authorization/roleAssignments/write'})) OR (@Request[Microsoft.Authorization/roleAssignments:RoleDefinitionId] ForAnyOfAnyValues:GuidEquals {$roles})) AND ((!(ActionMatches{'Microsoft.Authorization/roleAssignments/delete'})) OR (@Resource[Microsoft.Authorization/roleAssignments:RoleDefinitionId] ForAnyOfAnyValues:GuidEquals {$roles}))"
for name in $services; do az provider register --namespace Microsoft.$name --output none --wait; done
echo "Login:  $tenant/$subscription/$client/$group"
echo "Secret: $secret"
)
