# syntax=docker/dockerfile:1
FROM --platform=$BUILDPLATFORM node:22-alpine@sha256:83d923b3c7447fd998cbada9d918d67f64efc7375a104f4ce681f0e8cd496400 AS build
WORKDIR /src
COPY spa/ayrport/package.json spa/ayrport/package-lock.json ./
COPY spa/ayrport/vendor/ ./vendor/
RUN --mount=type=cache,target=/root/.npm \
    npm ci --ignore-scripts --no-audit --no-fund
COPY spa/ayrport/ ./
RUN npm run build -- --configuration=production

FROM nginxinc/nginx-unprivileged:1.31.7-alpine@sha256:b5047b9b76845eac124358373c6852377c52e4b05834a47647e955dd91cb8f1e AS runtime
# The base image can be weeks old: Alpine's fixes since then are installed here.
USER root
RUN apk upgrade --no-cache
USER 101
RUN rm -f /etc/nginx/conf.d/default.conf
ARG VERSION=0.0.0-dev
ARG REVISION=""
LABEL org.opencontainers.image.title="ayrport-frontend" \
      org.opencontainers.image.description="Ayrport web app, served by nginx" \
      org.opencontainers.image.source="https://github.com/jagveerllc/ayrport" \
      org.opencontainers.image.licenses="AGPL-3.0-only" \
      org.opencontainers.image.version="${VERSION}" \
      org.opencontainers.image.revision="${REVISION}"
COPY --link --chmod=0755 docker/nginx/templates/ /etc/nginx/templates/
COPY --link --chmod=0755 docker/nginx/snippets/ /etc/nginx/snippets/
COPY --link --chmod=0755 docker/nginx/entrypoint/ /docker-entrypoint.d/
COPY --link --from=build /src/dist/ayrport/browser/ /usr/share/nginx/html/
# The licenses of the web app's npm dependencies (NOTICE), which Angular writes next to browser/.
COPY --link --from=build /src/dist/ayrport/3rdpartylicenses.txt /usr/share/nginx/html/
ENV API_UPSTREAM="" \
    CSP_CONNECT_SRC="" \
    CSP_FRAME_SRC="" \
    CSP_WORK_SRC="" \
    CSP_IMG_SRC="" \
    CSP_SCRIPT_SRC="" \
    WORK_DELIVERY_ROOT_DOMAIN="" \
    NGINX_ENTRYPOINT_LOCAL_RESOLVERS="1" \
    PAGE_HEAD_UPSTREAM="" \
    NGINX_ENVSUBST_FILTER="^(API_UPSTREAM|PAGE_HEAD_UPSTREAM|CSP_[A-Z_]+|WORK_DELIVERY_ROOT_DOMAIN|NGINX_LOCAL_RESOLVERS)$"
EXPOSE 8080
HEALTHCHECK --interval=30s --timeout=3s --start-period=5s --retries=3 \
  CMD ["wget", "-q", "-O", "/dev/null", "http://127.0.0.1:8080/health"]
