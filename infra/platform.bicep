// Everything that outlives a release. Only this template assigns roles, so a release needs no permission to do so.

param location string

var data = loadJsonContent('data.json')
var suffix = uniqueString(resourceGroup().id)

// The smallest autoscale maximum. It idles at a tenth of this.
var maxThroughput = 1000

var cosmosReader = '00000000-0000-0000-0000-000000000001'
var cosmosContributor = '00000000-0000-0000-0000-000000000002'
var registryPull = subscriptionResourceId(
  'Microsoft.Authorization/roleDefinitions',
  '7f951dda-4ed3-4680-a7ca-43fe172d538d'
)
var eventHubsSender = subscriptionResourceId(
  'Microsoft.Authorization/roleDefinitions',
  '2b629674-e913-4c01-ae53-ef4638d8f975'
)
var eventHubsReceiver = subscriptionResourceId(
  'Microsoft.Authorization/roleDefinitions',
  'a638d3c7-ab3a-418d-83e6-5f17a39d4fde'
)
var blobContributor = subscriptionResourceId(
  'Microsoft.Authorization/roleDefinitions',
  'ba92f5b4-2d11-453d-a403-e96b0029c9fe'
)
var registryPush = subscriptionResourceId(
  'Microsoft.Authorization/roleDefinitions',
  '8311e382-0749-4cb8-b61a-304f252e45ec'
)
var metricsPublisher = subscriptionResourceId(
  'Microsoft.Authorization/roleDefinitions',
  '3913510d-42f4-4e42-8a64-420c390055eb'
)

// User-assigned, because an app needs its roles before its first start: it cannot even fetch its image without one.
resource redirect 'Microsoft.ManagedIdentity/userAssignedIdentities@2024-11-30' = {
  name: 'snipr-redirect'
  location: location
}

resource links 'Microsoft.ManagedIdentity/userAssignedIdentities@2024-11-30' = {
  name: 'snipr-links'
  location: location
}

resource analytics 'Microsoft.ManagedIdentity/userAssignedIdentities@2024-11-30' = {
  name: 'snipr-analytics'
  location: location
}

resource collector 'Microsoft.ManagedIdentity/userAssignedIdentities@2024-11-30' = {
  name: 'snipr-otel-collector'
  location: location
}

resource release 'Microsoft.ManagedIdentity/userAssignedIdentities@2024-11-30' = {
  name: 'snipr-release'
  location: location

  // The numbers keep a renamed or recreated repository with the same name from being trusted.
  resource github 'federatedIdentityCredentials' = {
    name: 'github'
    properties: {
      issuer: 'https://token.actions.githubusercontent.com'
      subject: 'repo:puwasurucs@69039497/snipr@1513358804:environment:production'
      audiences: ['api://AzureADTokenExchange']
    }
  }
}

var releaseRoles = {
  reader: 'acdd72a7-3385-48ef-bd42-f606fba81ae7'
  containerAppsContributor: '358470bc-b998-42bd-ab17-a7e34c199c0f'
  // Lets it give the apps their identities, and is also what allows it to run a deployment at all.
  managedIdentityOperator: 'f1a07417-d97a-45cb-824c-7a7467783830'
}

resource releaseAccess 'Microsoft.Authorization/roleAssignments@2022-04-01' = [
  for role in items(releaseRoles): {
    name: guid(resourceGroup().id, release.id, role.value)
    properties: {
      principalId: release.properties.principalId
      principalType: 'ServicePrincipal'
      roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', role.value)
    }
  }
]

var principals = {
  redirect: redirect.properties.principalId
  links: links.properties.principalId
  analytics: analytics.properties.principalId
}

resource registry 'Microsoft.ContainerRegistry/registries@2025-04-01' = {
  name: 'snipr${suffix}'
  location: location
  sku: {
    name: 'Basic'
  }
  properties: {
    adminUserEnabled: false
  }
}

resource pull 'Microsoft.Authorization/roleAssignments@2022-04-01' = [
  for service in ['redirect', 'links', 'analytics']: {
    name: guid(registry.id, service, registryPull)
    scope: registry
    properties: {
      principalId: principals[service]
      principalType: 'ServicePrincipal'
      roleDefinitionId: registryPull
    }
  }
]

resource push 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(registry.id, release.id, registryPush)
  scope: registry
  properties: {
    principalId: release.properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: registryPush
  }
}

resource cosmos 'Microsoft.DocumentDB/databaseAccounts@2026-03-15' = {
  name: 'snipr-${suffix}'
  location: location
  kind: 'GlobalDocumentDB'
  properties: {
    databaseAccountOfferType: 'Standard'
    // Can only be chosen at creation, and by one account per subscription: a second one fails to deploy.
    enableFreeTier: true
    locations: [
      {
        locationName: location
        failoverPriority: 0
        isZoneRedundant: true
      }
    ]
    consistencyPolicy: {
      defaultConsistencyLevel: 'Session'
    }
    disableLocalAuth: true
    minimalTlsVersion: 'Tls12'
    backupPolicy: {
      type: 'Continuous'
      continuousModeProperties: {
        // The only continuous tier without a charge.
        tier: 'Continuous7Days'
      }
    }
  }

  resource database 'sqlDatabases' = {
    name: data.database
    properties: {
      resource: {
        id: data.database
      }
    }

    // Each has its own throughput, so that neither clicks nor creations can slow down redirects.
    resource containers 'containers' = [
      for container in data.containers: {
        name: container.id
        properties: {
          resource: container
          options: {
            autoscaleSettings: {
              maxThroughput: maxThroughput
            }
          }
        }
      }
    ]
  }
}

var databaseRoles = [
  { service: 'redirect', container: 'links', role: cosmosReader }
  { service: 'links', container: 'links', role: cosmosContributor }
  { service: 'links', container: 'idempotency', role: cosmosContributor }
  { service: 'links', container: 'clicks', role: cosmosReader }
  { service: 'analytics', container: 'clicks', role: cosmosContributor }
]

resource databaseAccess 'Microsoft.DocumentDB/databaseAccounts/sqlRoleAssignments@2026-03-15' = [
  for access in databaseRoles: {
    parent: cosmos
    name: guid(cosmos.id, access.service, access.container, access.role)
    properties: {
      principalId: principals[access.service]
      roleDefinitionId: '${cosmos.id}/sqlRoleDefinitions/${access.role}'
      scope: '${cosmos.id}/dbs/${data.database}/colls/${access.container}'
    }
    dependsOn: [cosmos::database::containers]
  }
]

resource eventHubs 'Microsoft.EventHub/namespaces@2026-01-01' = {
  name: 'snipr-${suffix}'
  location: location
  sku: {
    name: 'Standard'
    tier: 'Standard'
    capacity: 1
  }
  properties: {
    disableLocalAuth: true
    minimumTlsVersion: '1.2'
    // It never scales back down, so a burst would raise the bill for good.
    isAutoInflateEnabled: false
  }

  resource clicks 'eventhubs' = {
    name: data.hub
    properties: {
      partitionCount: data.partitionCount
      retentionDescription: {
        cleanupPolicy: 'Delete'
        // The longest this tier allows, at no extra charge. It is how long the worker can be down without losing clicks.
        retentionTimeInHours: 168
      }
    }
  }
}

resource sendClicks 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(eventHubs::clicks.id, redirect.id, eventHubsSender)
  scope: eventHubs::clicks
  properties: {
    principalId: redirect.properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: eventHubsSender
  }
}

resource receiveClicks 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(eventHubs::clicks.id, analytics.id, eventHubsReceiver)
  scope: eventHubs::clicks
  properties: {
    principalId: analytics.properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: eventHubsReceiver
  }
}

resource storage 'Microsoft.Storage/storageAccounts@2026-04-01' = {
  name: 'snipr${suffix}'
  location: location
  kind: 'StorageV2'
  sku: {
    name: 'Standard_ZRS'
  }
  properties: {
    allowSharedKeyAccess: false
    allowBlobPublicAccess: false
    minimumTlsVersion: 'TLS1_2'
    supportsHttpsTrafficOnly: true
  }

  resource blobs 'blobServices' = {
    name: 'default'

    resource checkpoints 'containers' = {
      name: 'checkpoints'
    }
  }
}

resource savePositions 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(storage::blobs::checkpoints.id, analytics.id, blobContributor)
  scope: storage::blobs::checkpoints
  properties: {
    principalId: analytics.properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: blobContributor
  }
}

resource network 'Microsoft.Network/virtualNetworks@2025-07-01' = {
  name: 'snipr'
  location: location
  properties: {
    addressSpace: {
      addressPrefixes: ['10.0.0.0/16']
    }
  }

  // Its size cannot change once the environment uses it. This one holds about 1,200 replicas.
  resource apps 'subnets' = {
    name: 'apps'
    properties: {
      addressPrefix: '10.0.0.0/24'
      delegations: [
        {
          name: 'apps'
          properties: {
            serviceName: 'Microsoft.App/environments'
          }
        }
      ]
    }
  }
}

resource environment 'Microsoft.App/managedEnvironments@2026-01-01' = {
  name: 'snipr'
  location: location
  properties: {
    // Neither this nor the network can be changed later.
    zoneRedundant: true
    vnetConfiguration: {
      infrastructureSubnetId: network::apps.id
    }
    workloadProfiles: [
      {
        name: 'Consumption'
        workloadProfileType: 'Consumption'
      }
    ]
    // Sending to the workspace directly would need its key.
    appLogsConfiguration: {
      destination: 'azure-monitor'
    }
  }
}

resource logs 'Microsoft.OperationalInsights/workspaces@2025-07-01' = {
  name: 'snipr'
  location: location
  properties: {
    sku: {
      name: 'PerGB2018'
    }
    retentionInDays: 30
    // A mistake in logging can cost more than everything else together.
    workspaceCapping: {
      dailyQuotaGb: json('0.3')
    }
    features: {
      disableLocalAuth: true
    }
  }
}

// The only record of a container that stops before it can send telemetry.
resource containerLogs 'Microsoft.Insights/diagnosticSettings@2021-05-01-preview' = {
  name: 'logs'
  scope: environment
  properties: {
    workspaceId: logs.id
    logs: [
      {
        category: 'ContainerAppConsoleLogs'
        enabled: true
      }
      {
        category: 'ContainerAppSystemLogs'
        enabled: true
      }
    ]
  }
}

resource metrics 'Microsoft.Monitor/accounts@2025-10-03' = {
  name: 'snipr'
  location: location
}

resource insights 'Microsoft.Insights/components@2020-02-02' = {
  name: 'snipr'
  location: location
  kind: 'web'
  properties: {
    Application_Type: 'web'
    WorkspaceResourceId: logs.id
    DisableLocalAuth: true
  }
}

resource telemetryEndpoint 'Microsoft.Insights/dataCollectionEndpoints@2024-03-11' = {
  name: 'snipr'
  location: location
  properties: {
    networkAcls: {
      publicNetworkAccess: 'Enabled'
    }
  }
}

var telemetrySource = {
  enrichWithResourceAttributes: ['*']
  enrichWithReference: 'insights'
}

resource telemetryRule 'Microsoft.Insights/dataCollectionRules@2024-03-11' = {
  name: 'snipr'
  location: location
  properties: {
    dataCollectionEndpointId: telemetryEndpoint.id
    references: {
      applicationInsights: [
        {
          name: 'insights'
          resourceId: insights.id
        }
      ]
    }
    directDataSources: {
      otelMetrics: [
        union(telemetrySource, {
          name: 'metrics'
          streams: ['Custom-Metrics-Otel']
        })
      ]
      otelLogs: [
        union(telemetrySource, {
          name: 'logs'
          streams: ['Microsoft-OTel-Logs']
          replaceResourceIdWithReference: true
        })
      ]
      otelTraces: [
        union(telemetrySource, {
          name: 'traces'
          streams: ['Microsoft-OTel-Traces-Spans', 'Microsoft-OTel-Traces-Events', 'Microsoft-OTel-Traces-Resources']
          replaceResourceIdWithReference: true
        })
      ]
    }
    destinations: {
      monitoringAccounts: [
        {
          name: 'metrics'
          accountResourceId: metrics.id
        }
      ]
      logAnalytics: [
        {
          name: 'logs'
          workspaceResourceId: logs.id
        }
      ]
    }
    dataFlows: [
      {
        streams: ['Custom-Metrics-Otel']
        destinations: ['metrics']
      }
      {
        streams: [
          'Microsoft-OTel-Logs'
          'Microsoft-OTel-Traces-Spans'
          'Microsoft-OTel-Traces-Events'
          'Microsoft-OTel-Traces-Resources'
        ]
        destinations: ['logs']
      }
    ]
  }
}

resource sendTelemetry 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(telemetryRule.id, collector.id, metricsPublisher)
  scope: telemetryRule
  properties: {
    principalId: collector.properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: metricsPublisher
  }
}

output releaseClientId string = release.properties.clientId
