#!/usr/bin/env bash
# Runs another version of the identity provider and waits until it's ready. The current version
# keeps working until then, and stays if the new one doesn't start.
# Usage: infra/deploy-app.sh <image tag> [--database-updated]
set -euo pipefail

group=rg-lunair-identity-prd
app=ca-lunair-identity-prd
site=https://identity.lunair.mx
migrations=src/Lunair.Identity/Data/Migrations

tag=${1:?Give the tag of the image, such as 317d21d0706d-1}
database_updated=${2:-}

current=$(az containerapp show --resource-group "$group" --name "$app" \
  --query 'properties.template.containers[0].image' --output tsv)
echo "Running now: ${current##*:}"
echo "Deploying:   $tag"

# Tags start with their commit, which shows whether the two versions expect the same database.
current_commit=${current##*:}
current_commit=${current_commit%%-*}
if [[ $database_updated != --database-updated ]] &&
  ! git diff --quiet "$current_commit" "${tag%%-*}" -- "$migrations"; then
  echo "Not deployed: the database may need changes first. See \"Database changes\" in infra/README.md." >&2
  exit 1
fi

# A known name makes it possible to tell when this version is the one that's ready.
suffix="v$tag-$(printf '%x' "$(date +%s)")"
az containerapp update --resource-group "$group" --name "$app" --image "${current%:*}:$tag" \
  --revision-suffix "$suffix" --no-wait --output none

for _ in {1..60}; do
  sleep 5
  ready=$(az containerapp show --resource-group "$group" --name "$app" \
    --query properties.latestReadyRevisionName --output tsv)
  if [[ $ready == "$app--$suffix" ]]; then
    curl --fail --silent --show-error --max-time 60 --retry 5 --retry-all-errors --output /dev/null \
      "$site/.well-known/openid-configuration"
    echo "$tag is running at $site"
    exit 0
  fi
done

echo "$tag wasn't ready after 5 minutes, so the previous version is still running. Check the app's logs." >&2
exit 1
