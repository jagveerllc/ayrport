# Use a reviewed Node 24.22.3 bookworm-slim image by digest.
ARG NODE_IMAGE
FROM ${NODE_IMAGE}
WORKDIR /opt/ayrport-agent
COPY package.json package-lock.json ./
RUN npm ci --ignore-scripts --legacy-peer-deps --omit=optional --no-audit --no-fund \
    && npm cache clean --force
COPY broker.mjs contract.mjs run.mjs worker.mjs sqlite.mjs ./
RUN chmod -R a+rX /opt/ayrport-agent
USER node
EXPOSE 8080
CMD ["node", "broker.mjs"]
