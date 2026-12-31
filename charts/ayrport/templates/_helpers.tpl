{{/* What is Ayrport's own in the shared templates (_common.tpl), and its processing and game delivery. */}}

{{- define "ayrport.own.secretKeys" -}}
{{- if or .Values.config.commerce.creatorSales .Values.config.commerce.resources }}
- { key: delivery-check-key, setting: Commerce__DeliveryCheckKey, needed: true, by: config.commerce }
{{- end }}
{{- end }}

{{- define "ayrport.own.env" -}}
{{- $root := .root }}
{{- $v := $root.Values }}
{{- $worker := eq .role "worker" }}
- name: ArtifactProtocol__Version
  value: "3"
{{- if not $worker }}
{{- $c := $v.config }}
- name: Projects__Enabled
  value: {{ $c.projects.enabled | quote }}
- name: StudioMedia__Enabled
  value: {{ $c.studioMedia.enabled | quote }}
{{- $jobs := $c.studioMedia.jobs }}
{{- if $jobs.enabled }}
{{- include "ayrport.setting" (dict "name" "StudioMedia__Jobs" "value" (omit $jobs "existingSecret")) }}
- name: StudioMedia__Jobs__ApiKey
  {{- include "ayrport.secretKeyRef" (dict "name" $jobs.existingSecret "key" "media-api-key" "optional" false) | nindent 2 }}
{{- else }}
- name: StudioMedia__Jobs__Enabled
  value: "false"
{{- end }}
{{- if $c.remixes.enabled }}
- name: Remixes__Enabled
  value: "true"
{{- end }}
{{- $builds := $c.artifactBuilds }}
- name: ArtifactBuilds__Gateway
  value: {{ ternary $builds.gateway "" $builds.enabled | quote }}
{{- if $builds.enabled }}
- name: ArtifactBuilds__Token
  {{- include "ayrport.secretKeyRef" (dict "name" $builds.existingSecret "key" "artifact-build-token" "optional" false) | nindent 2 }}
{{- end }}
{{- $s := $c.suggestions }}
{{- if or $s.enabled $jobs.enabled }}
{{- include "ayrport.setting" (dict "name" "ProviderBudget" "value" $c.providerBudget) }}
{{- end }}
{{- if $s.enabled }}
{{- include "ayrport.setting" (dict "name" "Suggestions" "value" (omit $s "existingSecret")) }}
- name: Suggestions__Token
  {{- include "ayrport.secretKeyRef" (dict "name" $s.existingSecret "key" "assistant-token" "optional" false) | nindent 2 }}
{{- else }}
- name: Suggestions__Enabled
  value: "false"
{{- end }}
{{- end }}
{{- if and (not $worker) $v.config.administration.enabled }}
{{- include "ayrport.setting" (dict "name" "Administration" "value" (omit $v.config.administration "existingSecret")) }}
- name: Administration__SigningKey
  {{- include "ayrport.secretKeyRef" (dict "name" $v.config.administration.existingSecret "key" "administration-signing-key" "optional" false) | nindent 2 }}
{{- end }}
{{- /* A retention period that isn't set keeps everything. */}}
{{- range $section := list "catalog" "assistants" "operator" "foundingCatalog" "storage" "retention" }}
{{- include "ayrport.setting" (dict "name" (title $section) "value" (omit (index $v.config $section) "labels")) }}
{{- end }}
- name: Processing__Mode
  value: {{ $v.config.processing.mode | quote }}
- name: Processing__WorkerEnabled
  value: {{ $worker | quote }}
{{- if $worker }}
{{- include "ayrport.setting" (dict "name" "Processing" "value" (dict
  "RuntimeClassName" $v.config.processing.runtimeClassName "Namespace" $v.processor.serviceAccount.namespace
  "InstanceName" $root.Release.Name "JobServiceAccount" (include "ayrport.processor.serviceAccountName" $root)
  "Image" $v.processor.image "StorageAddresses" $v.processor.storageAddresses)) }}
{{- end }}
{{- $g := $v.gameContent }}
- name: GameDelivery__Enabled
  value: {{ $g.enabled | quote }}
{{- if $g.enabled }}
{{- include "ayrport.setting" (dict "name" "GameDelivery" "value" (dict "RootDomain" (lower $g.rootDomain) "Scheme" $g.scheme
  "Port" $g.port "AppOrigin" (include "ayrport.gameContent.appOrigin" $root)
  "RedirectSharedLibraries" $g.redirectSharedLibraries "SharedLibraries" $g.sharedLibraries)) }}
{{- end }}
{{- end }}

{{- define "ayrport.own.settings" -}}
{{- with .Values.config.catalog.labels }}
{{- toYaml (dict "Catalog" (dict "Labels" .)) }}
{{- end }}
{{- end }}

{{- define "ayrport.own.frontendEnv" -}}
- name: PAGE_HEAD_UPSTREAM
  value: {{ include "ayrport.backendUrl" . | quote }}
- name: CSP_GAME_SRC
  value: {{ and .Values.gameContent.enabled (include "ayrport.gameContent.source" .) | default "" | quote }}
{{- end }}

{{/* Assistants and scripts send a game's package beside the tools' own address. */}}
{{- define "ayrport.own.routes" -}}
- { path: /mcp/games }
{{- end }}

{{/* Every game origin goes to the API, which serves only checked game files there and refuses its own routes. */}}
{{- define "ayrport.own.hosts" -}}
{{- with .Values.gameContent }}
{{- if .enabled }}
{{- list (dict "name" "game-content" "host" (printf "*.%s" (lower .rootDomain)) "path" "/" "service" "backend"
  "port" $.Values.backend.service.port "parentRefs" .parentRefs) | toYaml }}
{{- end }}
{{- end }}
{{- end }}

{{/* GameDelivery:AppOrigin, the only origin that may frame a game. */}}
{{- define "ayrport.gameContent.appOrigin" -}}
{{- .Values.gameContent.appOrigin | default (include "ayrport.origin" (include "ayrport.publicUrl" .)) | trimSuffix "/" }}
{{- end }}

{{/* Every game origin, for the web app's Content-Security-Policy. */}}
{{- define "ayrport.gameContent.source" -}}
{{- $g := .Values.gameContent }}
{{- printf "%s://*.%s" $g.scheme (lower $g.rootDomain) }}
{{- with $g.port }}:{{ int . }}{{ end }}
{{- end }}

{{- define "ayrport.processingWorker.serviceAccountName" -}}
{{- .Values.processingWorker.serviceAccount.name | default (include "ayrport.componentName" (list . "processing-worker")) }}
{{- end }}

{{- define "ayrport.processor.serviceAccountName" -}}
{{- .Values.processor.serviceAccount.name | default (include "ayrport.componentName" (list . "processor")) }}
{{- end }}
