#!/usr/bin/env bash
# Gives one revision of the redirect service all traffic and stops the others, which would otherwise keep running and
# costing money. Finishes a release, and undoes a failed one.
set -euo pipefail

revision=$1
group=snipr

az containerapp ingress traffic set --name redirect --resource-group $group --output none \
  --revision-weight "$revision=100"
others=$(az containerapp revision list --name redirect --resource-group $group --output tsv \
  --query "[?properties.active && name != '$revision'].name")
for other in $others; do
  az containerapp revision deactivate --name redirect --resource-group $group --revision "$other" --output none
done
echo "$revision has all traffic."
