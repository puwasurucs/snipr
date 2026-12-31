targetScope = 'subscription'

@description('Must support availability zones.')
param location string = 'swedencentral'

param resourceGroupName string = 'snipr'

@description('Per month, in the currency of the subscription.')
param budgetAmount int

param budgetEmail string

@description('First day of the month of the first deployment, as yyyy-MM-dd. Azure refuses to change it later.')
param budgetStart string

// Covers the whole subscription, because Container Apps and Azure Monitor put billed resources in groups of their own.
resource budget 'Microsoft.Consumption/budgets@2024-08-01' = {
  name: 'snipr'
  properties: {
    category: 'Cost'
    amount: budgetAmount
    timeGrain: 'Monthly'
    timePeriod: {
      startDate: budgetStart
    }
    notifications: {
      actual: {
        enabled: true
        operator: 'GreaterThanOrEqualTo'
        threshold: 80
        thresholdType: 'Actual'
        contactEmails: [budgetEmail]
      }
      forecast: {
        enabled: true
        operator: 'GreaterThanOrEqualTo'
        threshold: 100
        thresholdType: 'Forecasted'
        contactEmails: [budgetEmail]
      }
    }
  }
}

resource resourceGroup 'Microsoft.Resources/resourceGroups@2025-04-01' = {
  name: resourceGroupName
  location: location
  // Nothing may cost money before the alert exists.
  dependsOn: [budget]
}

module platform 'platform.bicep' = {
  scope: resourceGroup
  params: {
    location: location
  }
}

output releaseClientId string = platform.outputs.releaseClientId
