// Everything a release changes. Deploy platform.bicep first, then push the images.

@description('Tag of the three images to run, such as a commit hash. A tag that moves would make a rollback impossible.')
param imageTag string

@description('Revision of the redirect service that has the traffic now. Empty for the first deployment.')
param redirectRevision string

param location string = resourceGroup().location

var data = loadJsonContent('data.json')
var suffix = uniqueString(resourceGroup().id)

resource environment 'Microsoft.App/managedEnvironments@2026-01-01' existing = {
  name: 'snipr'
}

resource registry 'Microsoft.ContainerRegistry/registries@2025-04-01' existing = {
  name: 'snipr${suffix}'
}

resource cosmos 'Microsoft.DocumentDB/databaseAccounts@2026-03-15' existing = {
  name: 'snipr-${suffix}'
}

resource eventHubs 'Microsoft.EventHub/namespaces@2026-01-01' existing = {
  name: 'snipr-${suffix}'
}

resource storage 'Microsoft.Storage/storageAccounts@2026-04-01' existing = {
  name: 'snipr${suffix}'
}

resource analyticsIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2024-11-30' existing = {
  name: 'snipr-analytics'
}

resource telemetryEndpoint 'Microsoft.Insights/dataCollectionEndpoints@2024-03-11' existing = {
  name: 'snipr'
}

resource telemetryRule 'Microsoft.Insights/dataCollectionRules@2024-03-11' existing = {
  name: 'snipr'
}

var database = { name: 'ConnectionStrings__cosmos', value: cosmos.properties.documentEndpoint }
var clicks = {
  name: 'ConnectionStrings__clicks'
  value: 'Endpoint=${eventHubs.name}.servicebus.windows.net;EntityPath=${data.hub}'
}
var telemetry = [
  { name: 'OTEL_EXPORTER_OTLP_ENDPOINT', value: 'http://otel-collector' }
  { name: 'OTEL_EXPORTER_OTLP_PROTOCOL', value: 'http/protobuf' }
]

var probes = [
  {
    // Starting includes connecting to the database, which may take 10 seconds when it does not answer.
    type: 'Startup'
    httpGet: { path: '/alive', port: 8080 }
    periodSeconds: 3
    failureThreshold: 10
  }
  {
    type: 'Liveness'
    httpGet: { path: '/alive', port: 8080 }
    // The default of one second would restart replicas that are only busy, during a peak.
    timeoutSeconds: 5
  }
  {
    type: 'Readiness'
    httpGet: { path: '/health', port: 8080 }
    periodSeconds: 5
  }
]

module redirect 'app.bicep' = {
  params: {
    name: 'redirect'
    location: location
    registryName: registry.name
    image: '${registry.properties.loginServer}/snipr-redirect:${imageTag}'
    env: concat([database, clicks, { name: 'OTEL_SERVICE_NAME', value: 'redirect' }], telemetry)
    ingress: { external: true, port: 8080 }
    probes: probes
    servingRevision: redirectRevision
    // One per zone, so that losing a zone leaves two running.
    minReplicas: 3
    maxReplicas: 10
    scaleRule: {
      name: 'http'
      // A guess until the load test in Azure. The platform counts requests per second, whatever this name says.
      http: { metadata: { concurrentRequests: '100' } }
    }
  }
}

module links 'app.bicep' = {
  params: {
    name: 'links'
    location: location
    registryName: registry.name
    image: '${registry.properties.loginServer}/snipr-links:${imageTag}'
    env: concat(
      [
        database
        { name: 'PublicBaseUrl', value: 'https://redirect.${environment.properties.defaultDomain}' }
        // Without this, all clients share one creation limit, because they all arrive from the proxy's address.
        { name: 'ASPNETCORE_FORWARDEDHEADERS_ENABLED', value: 'true' }
        { name: 'OTEL_SERVICE_NAME', value: 'links' }
      ],
      telemetry
    )
    ingress: { external: true, port: 8080 }
    probes: probes
    maxReplicas: 3
    scaleRule: {
      name: 'http'
      http: { metadata: { concurrentRequests: '50' } }
    }
  }
}

module analytics 'app.bicep' = {
  params: {
    name: 'analytics'
    location: location
    registryName: registry.name
    image: '${registry.properties.loginServer}/snipr-analytics:${imageTag}'
    env: concat(
      [
        database
        clicks
        { name: 'ConnectionStrings__blobs', value: storage.properties.primaryEndpoints.blob }
        { name: 'OTEL_SERVICE_NAME', value: 'analytics' }
      ],
      telemetry
    )
    probes: probes
    // Not zero: on the dashboard, no worker must always mean a fault.
    maxReplicas: 4
    scaleRule: {
      name: 'backlog'
      custom: {
        type: 'azure-eventhub'
        identity: analyticsIdentity.id
        metadata: {
          eventHubNamespace: eventHubs.name
          eventHubName: data.hub
          storageAccountName: storage.name
          blobContainer: 'checkpoints'
          checkpointStrategy: 'blobMetadata'
          // Clicks count as backlog until their window is saved, so a normal minute of clicks must stay below this.
          unprocessedEventThreshold: '100000'
        }
      }
    }
  }
}

var telemetryStreams = 'datacollectionRules/${telemetryRule.properties.immutableId}/streams'

module collector 'app.bicep' = {
  params: {
    name: 'otel-collector'
    location: location
    image: 'ghcr.io/open-telemetry/opentelemetry-collector-releases/opentelemetry-collector-contrib:0.167.0'
    args: ['--config=env:CONFIG']
    env: [
      { name: 'CONFIG', value: loadTextContent('collector.yaml') }
      {
        name: 'METRICS_ENDPOINT'
        value: '${telemetryEndpoint.properties.metricsIngestion.endpoint}/${telemetryStreams}/Custom-Metrics-Otel/otlp/v1/metrics'
      }
      {
        name: 'LOGS_ENDPOINT'
        value: '${telemetryEndpoint.properties.logsIngestion.endpoint}/${telemetryStreams}/Microsoft-OTLP-Logs/otlp/v1/logs'
      }
      {
        name: 'TRACES_ENDPOINT'
        value: '${telemetryEndpoint.properties.logsIngestion.endpoint}/${telemetryStreams}/Microsoft-OTLP-Traces/otlp/v1/traces'
      }
    ]
    ingress: { external: false, port: 4318 }
  }
}

output redirectUrl string = 'https://redirect.${environment.properties.defaultDomain}'
output linksUrl string = 'https://links.${environment.properties.defaultDomain}'
