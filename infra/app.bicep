param name string
param location string
param image string
param args string[] = []

param env { name: string, value: string }[] = []

@description('Name of the registry the image comes from. Empty for a public image.')
param registryName string = ''

@description('Leave out for an app that nothing calls.')
param ingress { external: bool, port: int }?

@description('Revision that keeps all traffic until the new one is tested. Empty when there is none yet. Leave out to switch as soon as the new one is ready.')
param servingRevision string?

param minReplicas int = 1
param maxReplicas int = 1
param scaleRule resourceInput<'Microsoft.App/containerApps@2026-01-01'>.properties.template.scale.rules[*]?

@description('Leave out to let the platform only check that the port is open.')
param probes resourceInput<'Microsoft.App/containerApps@2026-01-01'>.properties.template.containers[*].probes = []

resource environment 'Microsoft.App/managedEnvironments@2026-01-01' existing = {
  name: 'snipr'
}

resource identity 'Microsoft.ManagedIdentity/userAssignedIdentities@2024-11-30' existing = {
  name: 'snipr-${name}'
}

resource app 'Microsoft.App/containerApps@2026-01-01' = {
  name: name
  location: location
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${identity.id}': {}
    }
  }
  properties: {
    environmentId: environment.id
    workloadProfileName: 'Consumption'
    configuration: {
      activeRevisionsMode: servingRevision == null ? 'Single' : 'Multiple'
      registries: empty(registryName)
        ? []
        : [
            {
              server: '${registryName}.azurecr.io'
              identity: identity.id
            }
          ]
      ingress: ingress == null
        ? null
        : {
            external: ingress!.external
            targetPort: ingress!.port
            // Calls between apps stay inside the environment and have no certificate.
            allowInsecure: !ingress!.external
            traffic: empty(servingRevision)
              ? [{ latestRevision: true, weight: 100 }]
              : [{ revisionName: servingRevision!, weight: 100 }]
          }
    }
    template: {
      containers: [
        {
          name: name
          image: image
          args: args
          // Also tells the Azure libraries to sign in with this identity and nothing else.
          env: concat([{ name: 'AZURE_CLIENT_ID', value: identity.properties.clientId }], env)
          resources: {
            cpu: json('0.25')
            memory: '0.5Gi'
          }
          probes: probes
        }
      ]
      scale: {
        minReplicas: minReplicas
        maxReplicas: maxReplicas
        rules: scaleRule == null ? [] : [scaleRule!]
      }
    }
  }
}
