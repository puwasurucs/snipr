#!/usr/bin/env bash
# Releases one version. If it fails, run give-traffic.sh with the old revision: this script does not undo anything
# itself, because it cannot do so when it is killed.
set -euo pipefail

tag=$1
serving=$2 # Revision that has the traffic now. Empty for the first release.
group=snipr

outputs=$(az deployment group create --resource-group $group --name "release-$tag" --template-file infra/apps.bicep \
  --parameters imageTag="$tag" redirectRevision="$serving" --query properties.outputs --output json)
links=$(jq --raw-output .linksUrl.value <<< "$outputs")
new=$(az containerapp show --name redirect --resource-group $group --query properties.latestRevisionName --output tsv)

# Trying a failed release again changes nothing in the template, so Azure keeps the revision that was stopped.
active=$(az containerapp revision show --name redirect --resource-group $group --revision "$new" \
  --query properties.active --output tsv)
if [[ $active != true ]]; then
  az containerapp revision activate --name redirect --resource-group $group --revision "$new" --output none
fi

echo "Testing $new at its own address."
address=$(az containerapp revision show --name redirect --resource-group $group --revision "$new" \
  --query properties.fqdn --output tsv)
code=$(curl --silent --show-error --fail --retry 30 --retry-delay 2 --retry-all-errors "$links/api/links" \
  --json "{\"url\":\"https://example.com/\",\"expiresAt\":\"$(date --utc --date tomorrow +%FT%TZ)\"}" | jq --raw-output .code)
answer=$(curl --silent --show-error --fail --retry 30 --retry-delay 2 --retry-all-errors --output /dev/null \
  --write-out '%{http_code} %{redirect_url}' "https://$address/$code")
[[ $answer == "302 https://example.com/" ]] || { echo "Expected a redirect, got: $answer"; exit 1; }

if [[ -n $serving && $new != "$serving" ]]; then
  echo "Sending 10% of the traffic to $new."
  az containerapp ingress traffic set --name redirect --resource-group $group --output none \
    --revision-weight "$serving=90" "$new=10"
  start=$(date --utc +%FT%TZ)
  # Requests of our own, so that there is something to judge when nobody else visits. Metrics arrive a few minutes
  # late, which is why this takes so long.
  for _ in {1..240}; do
    curl --silent --max-time 5 --output /dev/null "https://$address/$code" || true
    sleep 2
  done

  app=$(az containerapp show --name redirect --resource-group $group --query id --output tsv)
  count() {
    az monitor metrics list --resource "$app" --metrics Requests --aggregation Total --interval PT1M \
      --start-time "$start" --filter "revisionName eq '$new'$1" --output tsv \
      --query "sum(value[].timeseries[].data[].total | [?@ != null])"
  }
  total=$(count "")
  errors=$(count " and statusCodeCategory eq '5xx'")
  echo "$errors of $total requests failed."
  # No requests at all means that the metrics are missing, not that all is well.
  awk "BEGIN { exit !($total > 0 && $errors * 100 <= $total) }"

  az containerapp ingress traffic set --name redirect --resource-group $group --output none \
    --revision-weight "$serving=0" "$new=100"
fi

echo "Testing everything together."
SNIPR_URL=$links npm --prefix src/Snipr.Web test

infra/give-traffic.sh "$new"
