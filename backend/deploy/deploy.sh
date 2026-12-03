#!/usr/bin/env bash
# Pulls the latest code and restarts the stack. Run on the server as the deploy user,
# or from your machine:  ssh deploy@<server> /opt/totalhomeaid/backend/deploy/deploy.sh
set -euo pipefail
cd "$(dirname "$0")/.."   # backend/

BRANCH=${1:-main}
git fetch -q origin "$BRANCH"
git checkout -q "$BRANCH"
git reset -q --hard "origin/$BRANCH"
echo "Deploying $(git log --oneline -1)"

docker compose build --pull api
docker compose up -d --remove-orphans
docker image prune -f >/dev/null

# Wait for the API to answer through Caddy's internal network.
for i in $(seq 1 30); do
  if docker compose exec -T caddy wget -q -O /dev/null http://api:8080/health/ready 2>/dev/null; then
    echo "Healthy."; docker compose ps --format '{{.Service}}: {{.Status}}'; exit 0
  fi
  sleep 2
done
echo "API did not become healthy:"; docker compose logs --tail 50 api; exit 1
