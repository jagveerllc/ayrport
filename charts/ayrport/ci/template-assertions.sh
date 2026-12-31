#!/usr/bin/env bash
# What Ayrport's chart must do: the checks that every app has (checks.sh), then its own.
# shellcheck source=charts/ayrport/ci/checks.sh
. "$(dirname "${BASH_SOURCE[0]}")/checks.sh"

publishing=(-f "$ci/hosted-values.yaml" -f "$ci/publishing-values.yaml")
published=$(render "${publishing[@]}")
backend=$(doc Deployment t-ayrport-backend <<<"$published")
worker=$(doc Deployment t-ayrport-processing-worker <<<"$published")

echo "# Private administration"

expect_lacks "selection stays local by default" "$published" Administration__ administration-signing-key
expect_refused "jam controls require delegation" "config.administration.jamsEnabled" --set config.administration.jamsEnabled=true
delegated=(--set config.administration.enabled=true)
expect_refused "delegation needs operators" "config.administration.subjects" "${delegated[@]}"
delegated+=(--set 'config.administration.subjects={curator}')
expect_refused "delegation needs a signing key" "config.administration.existingSecret" "${delegated[@]}"
delegated+=(--set config.administration.existingSecret=operator-key)
selection=$(rendered "${publishing[@]}" "${delegated[@]}" --set config.administration.jamsEnabled=true)
expect_has "only the API receives the key" "$(doc Deployment t-ayrport-backend <<<"$selection")" \
  'name: Administration__Enabled' 'name: Administration__JamsEnabled' 'name: Administration__Subjects__0' 'name: Administration__SigningKey' \
  'name: operator-key' 'key: administration-signing-key'
expect_lacks "no worker receives the key" "$(doc Deployment t-ayrport-processing-worker <<<"$selection")" Administration__ administration-signing-key
expect_lacks "the private paths have no public route" "$selection" /internal/administration
expect_refused "extra settings cannot override delegation" "set it in config.administration" --set config.extraAppSettings.Administration.Enabled=true
expect_refused "extra environment cannot override delegation" "set it in config.administration" --set 'backend.extraEnv[0].name=Administration__Enabled' --set-string 'backend.extraEnv[0].value=true'

support=$(rendered "${publishing[@]}" --set 'backend.extraEnv[0].name=AdministrationSupport__Enabled' --set-string 'backend.extraEnv[0].value=true')
expect_has "Support is its own section" "$(doc Deployment t-ayrport-backend <<<"$support")" 'name: AdministrationSupport__Enabled'
expect_lacks "the processor does not run Support" "$(doc Deployment t-ayrport-processing-worker <<<"$support")" AdministrationSupport__
expect_refused "no colon override" "set it in config.administration" --set 'config.extraAppSettings.Administration:Enabled=true'

echo "# Community remix pilot"
expect_lacks "community offers default off" "$published" Remixes__
remixes=$(render "${publishing[@]}" --set config.remixes.enabled=true)
expect_has "community offers on the API" "$(doc Deployment t-ayrport-backend <<<"$remixes")" 'name: Remixes__Enabled'
expect_lacks "no authoring options on the processor" "$(doc Deployment t-ayrport-processing-worker <<<"$remixes")" Remixes__
expect_refused "no unreviewed remix flag override" "config.remixes" --set 'config.extraAppSettings.Remixes:Enabled=true'

echo "# Multimedia Studio"
studio="$chart/examples/authoring"
for env in Projects__Enabled StudioMedia__Enabled StudioMedia__Jobs__Enabled Suggestions__Enabled; do
  expect_has "API defaults $env off" "$(grep -A1 "name: $env" <<<"$backend")" 'value: "false"'
done
expect_lacks "no paid or build secrets by default" "$published" media-api-key assistant-token artifact-build-token
for deployment in "$backend" "$worker"; do
  expect_has "one release protocol" "$(grep -A1 'name: ArtifactProtocol__Version' <<<"$deployment")" 'value: "3"'
done
expect_refused "Studio requires publishing" "config.projects.enabled" -f "$studio/manual.yaml"
manual=("${publishing[@]}" -f "$studio/manual.yaml")
selection=$(render "${manual[@]}")
expect_has "the API enables Studio" "$(grep -A1 'name: Projects__Enabled' <<<"$selection")" 'value: "true"'
expect_lacks "manual editing needs no gateway" "$selection" Suggestions__Token ArtifactBuilds__Token StudioMedia__Jobs__ApiKey ProviderBudget__
expect_refused "authoring must be available" "config.features.authoring" "${manual[@]}" --set config.features.authoring=false
expect_refused "cannot shadow projects" "config.projects" --set 'config.extraAppSettings.Projects:Enabled=true'
builds=("${manual[@]}" -f "$studio/builds.yaml")
expect_has "isolated build token" "$(setting ArtifactBuilds__Token "${builds[@]}")" 'key: artifact-build-token'
expect_refused "HTTPS build root" "config.artifactBuilds" "${builds[@]}" --set config.artifactBuilds.gateway=http://build.example.invalid/
expect_refused "no embedded build credentials" "config.artifactBuilds" "${builds[@]}" --set config.artifactBuilds.gateway=https://user@example.invalid/
expect_refused "no raw build keys" "config.artifactBuilds" --set 'backend.extraEnv[0].name=ArtifactBuilds__Token,backend.extraEnv[0].value=bad'

echo "# Optional media and selected text"
expect_refused "gateway requires configured budgets" "config.studioMedia.jobs" --set config.studioMedia.jobs.enabled=true
expect_refused "gateway key cannot be in app settings" "config.studioMedia" --set 'config.extraAppSettings.StudioMedia:Jobs:ApiKey=invalid'
media=("${manual[@]}" -f "$studio/media.yaml")
selection=$(render "${media[@]}")
expect_has "generation requires distinct credentials" "$(doc Deployment t-ayrport-backend <<<"$selection")" \
  'name: StudioMedia__Jobs__ApiKey' 'key: media-api-key' 'name: StudioMedia__Jobs__Workspaces__0' 'name: StudioMedia__Jobs__Installation__CostMicros'
expect_refused "media respects shared budget" "config.providerBudget" "${media[@]}" --set config.providerBudget.workspaceMicros=9999
voice=(--set config.studioMedia.jobs.voice.enabled=true --set config.studioMedia.jobs.voice.model=example
  --set config.studioMedia.jobs.voice.disclosure=test --set config.studioMedia.jobs.voice.maxCostMicros=8500)
expect_refused "a voice needs an approved list" "approved voices and languages" "${media[@]}" "${voice[@]}"
voice+=(--set 'config.studioMedia.jobs.voice.voices[0]=studio-1' --set 'config.studioMedia.jobs.voice.languages[0]=en-US')
expect_has "audio-only deployment" "$(render "${media[@]}" "${voice[@]}" --set-string config.studioMedia.jobs.model=)" \
  'name: StudioMedia__Jobs__Voice__Voices__0' 'name: StudioMedia__Jobs__Voice__Languages__0'
expect_refused "the most expensive provider must fit" "spending allowance" "${media[@]}" "${voice[@]}" --set config.studioMedia.jobs.voice.maxCostMicros=300000

pilot=("${manual[@]}" -f "$studio/assistant.yaml")
expect_refused "closed without a token limit" "needs positive requests" "${pilot[@]}" --set config.suggestions.person.tokens=32767
expect_refused "closed without a spending ceiling" "config.providerBudget" "${pilot[@]}" --set config.providerBudget.installationMicros=0
expect_refused "requires separate key" "assistant-token" "${pilot[@]}" --set config.suggestions.existingSecret=
expect_refused "no arbitrary broker path" "assistant-token" "${pilot[@]}" --set config.suggestions.endpoint=https://broker.example.org/chat
expect_refused "no old suggestion actions" "actions" --set 'config.suggestions.actions={rewrite}'
expect_refused "no old provider keys" "ai" --set config.suggestions.ai.provider=gemini
selection=$(render "${pilot[@]}" -f "$studio/builds.yaml" -f "$studio/media.yaml")
expect_has "only API receives paid grants" "$(doc Deployment t-ayrport-backend <<<"$selection")" \
  'name: Suggestions__Workspaces__0' 'name: Suggestions__Provider' 'name: Suggestions__Person__Tokens' \
  'name: Suggestions__Model' 'name: Suggestions__Token' 'key: assistant-token' \
  'name: ProviderBudget__PersonMicros' 'name: ProviderBudget__WorkspaceMicros' 'name: ProviderBudget__InstallationMicros'
expect_lacks "worker cannot spend or build" "$(doc Deployment t-ayrport-processing-worker <<<"$selection")" \
  Projects__ Suggestions__ Ai__ ProviderBudget__ ArtifactBuilds__ StudioMedia__ assistant-token media-api-key artifact-build-token
expect_lacks "no model key on the API" "$selection" Ai__ ai-api-key
expect_refused "cannot shadow budget" "config.providerBudget" --set 'config.extraAppSettings.ProviderBudget:PersonMicros=9000000'
expect_refused "cannot forward key to worker" "set it in config" --set 'processingWorker.extraEnv[0].name=Ai__ApiKey' --set 'processingWorker.extraEnv[0].value=test'

echo "# Founding catalog"

curated=$(rendered "${publishing[@]}" --set config.foundingCatalog.enabled=true \
  --set 'config.foundingCatalog.workspaceIds={team}' --set 'config.foundingCatalog.publisherSubjects={member}' \
  --set 'config.foundingCatalog.automationIds={agent}')
for name in backend processing-worker; do
  expect_has "curated release reaches the $name" "$(doc Deployment "t-ayrport-$name" <<<"$curated")" \
    'name: FoundingCatalog__Enabled' 'name: FoundingCatalog__WorkspaceIds__0' 'name: FoundingCatalog__PublisherSubjects__0' 'name: FoundingCatalog__AutomationIds__0'
done
expect_refused "exact workspace IDs" "/config/foundingCatalog/workspaceIds" --set 'config.foundingCatalog.workspaceIds={ padded}'
expect_refused "no override in settings" "set it in config.foundingCatalog" --set config.extraAppSettings.FoundingCatalog.Enabled=true
expect_refused "no override in environment" "set it in config.foundingCatalog" --set 'backend.extraEnv[0].name=FoundingCatalog__Enabled' --set-string 'backend.extraEnv[0].value=true'

echo "# Kinds, labels and what is sold"

expect_has "one runtime" "$(setting Catalog__EnabledKinds__0)" 'value: "game"'
expect_lacks "no legacy settings" "$api" Catalog__EnabledKinds__1 Stories__
catalog="$chart/examples/catalog"
expect_has "arcade uses isolated origins" "$(rendered "${publishing[@]}" -f "$catalog/arcade.yaml")" "GameDelivery__RootDomain"
expect_has "a private community has no public pages" "$(setting Features__PublicAccess -f "$catalog/private-community.yaml")" 'value: "false"'
expect_has "Studio's own tools can be off" "$(setting Features__Authoring --set config.features.authoring=false)" 'value: "false"'
for kinds in story other poem,poem; do
  expect_refused "kinds can't be $kinds" "enabledKinds" --set "config.catalog.enabledKinds={$kinds}"
done
for name in t-ayrport t-ayrport-migrate; do
  expect_has "labels are in the settings file $name" "$(doc ConfigMap "$name" <<<"$published")" '"key": "historical-fiction"' '"de": "Historische Romane"'
done
expect_lacks "...and nowhere else" "$published" Catalog__Labels
expect_refused "...which is their one place" "set it in config.catalog instead" --set 'config.extraAppSettings.Catalog.Labels.game[0].key=style'
expect_refused "labels are of a kind" "invalid propertyName 'book'" --set-json 'config.catalog.labels={"book":[]}'
expect_refused "...with values or a yes or no" "/config/catalog/labels/game/0" --set-json 'config.catalog.labels={"game":[{"key":"style","name":"Style"}]}'
expect_refused "...a key that an address can have" "/config/catalog/labels/game/0/key" \
  --set-json 'config.catalog.labels={"game":[{"key":"Story type","name":"Story type","boolean":true}]}'
expect_refused "...and names in the web app's languages" "invalid propertyName 'de-AT'" \
  --set-json 'config.catalog.labels={"game":[{"key":"calm","name":"Calm","names":{"de-AT":"Ruhig"},"boolean":true}]}'
expect_has "Studio marketplace opt-in reaches the API" \
  "$(setting Commerce__CreatorSales --set config.commerce.creatorSales=true,secrets.deliveryCheckKey=example)" 'value: "true"'
expect_secret delivery-check-key Commerce__DeliveryCheckKey --set config.commerce.creatorSales=true
expect_refused "only a boolean enables Studio listings" "/config/commerce/creatorSales" --set-string config.commerce.creatorSales=yes
title=abcdef12-3456-4456-8123-001122334455
expect_secret delivery-check-key Commerce__DeliveryCheckKey --set "config.commerce.resources.$title=winter-pass"
sold=$(rendered "${publishing[@]}" -f "$chart/examples/commerce.yaml")
for part in backend processing-worker; do
  expect_has "a title that is sold reaches the $part" "$(doc Deployment "t-ayrport-$part" <<<"$sold" | tr '[:upper:]' '[:lower:]')" "name: commerce__resources__$title" 'value: "winter-pass"'
done
expect_refused "...by its publication's id" "invalid propertyName" --set config.commerce.resources.hello=reader
expect_refused "...and a name that Accounts can have" "/config/commerce/resources" --set "config.commerce.resources.$title=Bad!"

expect_has "a chatbot's file host reaches the API" "$(setting Assistants__FileHosts__0 --set 'config.assistants.fileHosts={files.example.com}')" 'value: "files.example.com"'
expect_refused "...as a host, not an address" "/config/assistants/fileHosts/0" --set 'config.assistants.fileHosts={https://files.example.com}'

echo "# Publishing: processor Jobs in a namespace of their own"
expect_refused "API cannot dispatch Jobs" "dedicated identity" "${publishing[@]}" --set processingWorker.serviceAccount.name=ayrport-api
expect_refused "migrations cannot dispatch Jobs" "dedicated identity" "${publishing[@]}" --set processingWorker.serviceAccount.name=ayrport-migrate-staging
expect_refused "processor runs under an unprivileged account" "dedicated unprivileged identity" "${publishing[@]}" --set processor.serviceAccount.name=default
expect_refused "untrusted uploads stay apart from releases" "separate upload and release buckets" "${publishing[@]}" --set config.storage.releaseBucket=example-uploads

expect_lacks "publishing is off by default" "$default" processing-worker "kind: Role"
expect_has "the worker starts Jobs there" "$worker" 'name: Processing__Mode' 'value: "job"' 'name: Processing__Namespace' 'value: "ayrport-process"' \
  'name: Processing__InstanceName' 'name: Processing__JobServiceAccount' 'value: "ayrport-processor"' 'name: Processing__Image' \
  'name: Processing__RuntimeClassName' 'value: "gvisor"' "type: Recreate" "serviceAccountName: ayrport-processing-worker"
expect_has "...with the only token of the release" "$worker" "automountServiceAccountToken: true"
expect_same "...which no other pod has" "1" "$(grep -c 'automountServiceAccountToken: true' <<<"$published")"
expect_has "the API never starts one" "$(grep -A1 'name: Processing__WorkerEnabled' <<<"$backend")" 'value: "false"'
expect_has "both have the buckets and Accounts" "$worker" 'value: "example-uploads"' 'value: "example-releases"' "name: Accounts__ClientSecret"
role=$(doc Role t-ayrport-processing-jobs <<<"$published")
expect_has "the worker may manage Jobs there" "$role" "namespace: ayrport-process" "resources: [jobs]" "verbs: [create, get, list, watch, delete]"
expect_lacks "...and nothing else" "$role" secrets pods serviceaccounts "*"
expect_has "...it alone" "$(doc RoleBinding t-ayrport-processing-jobs <<<"$published")" "name: ayrport-processing-worker" "namespace: ns"
processor=$(doc ServiceAccount ayrport-processor <<<"$published")
expect_has "a processor has no token" "$processor" "namespace: ayrport-process" "automountServiceAccountToken: false"
expect_lacks "...and no identity" "$processor" "annotations:"
expect_has "there are only so many" "$(doc ResourceQuota t-ayrport-processor <<<"$published")" "namespace: ayrport-process" 'count/jobs.batch: "4"'
expect_has "a processor reaches public HTTPS and DNS alone, whatever networkPolicy.enabled says" \
  "$(rendered "${publishing[@]}" --set networkPolicy.enabled=false | doc NetworkPolicy t-ayrport-processor)" \
  "namespace: ayrport-process" "ingress: []" "- 10.0.0.0/8" "- 169.254.0.0/16" "- 168.63.129.16/32" "- fc00::/7" "port: 443"
storage=("${publishing[@]}" --set 'processor.storageAddresses={199.36.153.8,199.36.153.9}')
expect_has "...or its storage alone" "$(rendered "${storage[@]}" | doc NetworkPolicy t-ayrport-processor)" "cidr: 199.36.153.8/32" "cidr: 199.36.153.9/32" "port: 443"
expect_lacks "...without DNS or another address" "$(rendered "${storage[@]}" | doc NetworkPolicy t-ayrport-processor)" "0.0.0.0/0" "::/0" "port: 53"
expect_has "...which the worker tells its Jobs" "$(rendered "${storage[@]}" | doc Deployment t-ayrport-processing-worker)" "name: Processing__StorageAddresses__1" 'value: "199.36.153.9"'
expect_has "the worker reaches the Kubernetes API too, and nobody reaches it" "$(doc NetworkPolicy t-ayrport-processing-worker <<<"$published")" "policyTypes: [Ingress, Egress]" "port: 6443"
expect_lacks "...by any port" "$(doc NetworkPolicy t-ayrport-processing-worker <<<"$published")" "ingress:"
worker_alone=$(rendered "${publishing[@]}" --set networkPolicy.allowExternalEgress=false | doc NetworkPolicy t-ayrport-processing-worker)
expect_lacks "allowExternalEgress=false is for the worker too" "$worker_alone" "port: 443" "port: 5432"
expect_has "...but for the Kubernetes API, and never on a metadata server" "$worker_alone" "port: 6443" "- 169.254.0.0/16" "- 168.63.129.16/32"
expect_refused "extraEnv of the worker isn't another place for a setting" "set it in config instead" "${publishing[@]}" \
  --set 'processingWorker.extraEnv[0].name=Accounts__Url,processingWorker.extraEnv[0].value=x'
while read -r description message values; do
  expect_refused "refused: ${description//_/ }" "$message" "${publishing[@]}" --set "$values"
done <<'END'
Jobs_without_buckets /config/storage/mode config.storage.mode=disabled
storage_with_one_bucket /config/storage config.storage.releaseBucket=
storage_in_the_pod /config/storage/mode config.storage.mode=local
processing_in_the_pod /config/processing/mode config.processing.mode=local
Jobs_without_the_worker /processingWorker/enabled processingWorker.enabled=false
two_workers /processingWorker/replicaCount processingWorker.replicaCount=2
the_worker_without_a_processor /processor/enabled processor.enabled=false
a_processor_without_a_namespace /processor/serviceAccount/namespace processor.serviceAccount.namespace=
an_image_without_a_digest /processor/image processor.image=registry.example.org/ayrport-processor:latest
storage_by_its_name /processor/storageAddresses/0 processor.storageAddresses={storage.googleapis.com}
END
expect_refused "a processor never runs beside the app" "must not be the release's namespace" "${publishing[@]}" --set processor.serviceAccount.namespace=ns

expect_has "assistants and scripts upload beside the tools' address" "$via_ingress" "/mcp/games prefix backend"

echo "# Games on origins of their own"

expect_has "the API serves them, for the app's frame alone" "$backend" 'name: GameDelivery__RootDomain' 'value: "games.example.net"' \
  'name: GameDelivery__AppOrigin' 'value: "https://ayrport.example.org"' 'name: GameDelivery__Scheme' 'value: "https"'
expect_has "a Gateway sends every one of them to the API, through their own listener" "$(doc HTTPRoute t-ayrport-game-content <<<"$published")" \
  '*.games.example.net' "name: t-ayrport-backend" "sectionName: games-wildcard"
games=(--set gameContent.enabled=true --set gameContent.rootDomain=games.example.net)
expect_has "...and so does an Ingress" "$(rendered -f "$ci/ingress-values.yaml" "${games[@]}")" 'host: "*.games.example.net"'
expect_has "the web app may frame them, at their port" "$(variable frontend CSP_GAME_SRC "${games[@]}" --set gameContent.port=8443)" 'value: "https://*.games.example.net:8443"'
expect_has "...which the API knows" "$(setting GameDelivery__Port "${games[@]}" --set gameContent.port=8443)" 'value: "8443"'
expect_lacks "there are none by default" "$default" GameDelivery__RootDomain game-content
library() { echo "gameContent.sharedLibraries=[{\"name\":\"engine-v1\",\"kind\":\"${1:-wasm}\",\"sha256\":\"${2:-0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef}\"}]"; }
libraries=$(deployment backend "${games[@]}" --set-json "$(library)" --set gameContent.redirectSharedLibraries=false)
expect_has "engines that games share come with their digest" "$libraries" "name: GameDelivery__SharedLibraries__0__Name" "name: GameDelivery__SharedLibraries__0__Sha256"
expect_has "...and can wait before games are sent to them" "$(grep -A1 RedirectSharedLibraries <<<"$libraries")" 'value: "false"'
expect_refused "...a whole digest" "/gameContent/sharedLibraries/0/sha256" "${games[@]}" --set-json "$(library wasm abc)"
expect_refused "...never a page" "/gameContent/sharedLibraries/0/kind" "${games[@]}" --set-json "$(library html)"
expect_refused "...with games on" "sharedLibraries requires gameContent.enabled" --set-json "$(library)"
expect_refused "...and one place" "set it in gameContent instead" "${games[@]}" --set 'config.extraAppSettings.GameDelivery.SharedLibraries[0].Name=x'
expect_refused "games need a domain" "/gameContent" --set gameContent.enabled=true
expect_refused "...by its name" "/gameContent/rootDomain" --set gameContent.rootDomain=https://games.example.net
expect_refused "...over HTTPS" "gameContent.scheme must be https" "${games[@]}" --set gameContent.scheme=http
for value in config.publicUrl=https://games.example.net config.publicUrl=https://app.games.example.net config.accounts.issuer=https://id.games.example.net/realms/a; do
  expect_refused "...where nothing else is (${value%%=*})" "must not be gameContent.rootDomain or under it" "${games[@]}" --set "$value"
done

echo "# Retention, operators, the database and the web app"

expect_lacks "everything is kept by default" "$api" Retention__
expect_has "...and else for as many days as you say" "$worker" "name: Retention__InactiveReleasesDays" 'value: "180"'
expect_lacks "...the others still kept" "$worker" Retention__OrphanedUploadsDays
for days in 0 3651; do expect_refused "...not $days" "/config/retention/hiddenGamesDays" --set "config.retention.hiddenGamesDays=$days"; done
expect_has "operators reach the API" "$backend" "name: Operator__Subjects__0"
expect_refused "...as their exact subjects" "/config/operator/subjects" --set 'config.operator.subjects={ padded}'
expect_has "the web app asks the API for the heads of public pages, with a Gateway too" "$(variable frontend PAGE_HEAD_UPSTREAM -f "$ci/hosted-values.yaml")" \
  'value: "http://t-ayrport-backend.ns.svc.cluster.local:8080"'
expect_has "a proxy that isn't listed is said after an install" "$(notes -f "$ci/ingress-values.yaml")" "knownNetworks is empty"
expect_lacks "...and one that is listed isn't" "$(notes -f "$ci/hosted-values.yaml")" "knownNetworks is empty"
expect_lacks "nothing is for one cloud alone" "$published" HealthCheckPolicy networking.gke.io

finish
