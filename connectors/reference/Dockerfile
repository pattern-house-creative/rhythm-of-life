# The reference board, a connector provider packaged and deployed apart from the Rhythm engine.
#
#   docker build --build-arg CONNECTOR_VERSION=1.0.0 -t rhythm-connector-reference:1.0.0 connectors/reference
#
# No dependencies: Node's own modules only. Runs as the image's non-root "node" user with a read-only root
# filesystem; its one writable place is /data, the board's volume.
ARG NODE_IMAGE=node:24-alpine@sha256:116b800c3754b440ee0aa3ed2f20f5bf3d99a554bfd9adeea09ea8017f6e85f5

FROM ${NODE_IMAGE}
ARG CONNECTOR_VERSION=0.0.0
ENV NODE_ENV=production \
    PORT=8080 \
    BOARD_DATA=/data \
    BOARD_HOST_TOKEN_FILE=/run/secrets/host_token \
    CONNECTOR_VERSION=${CONNECTOR_VERSION}
LABEL org.opencontainers.image.title="Rhythm reference connector" \
      org.opencontainers.image.version="${CONNECTOR_VERSION}" \
      org.opencontainers.image.licenses="Apache-2.0"
WORKDIR /app
COPY connector.json board.mjs server.mjs accounts.mjs ./
RUN mkdir -p /data && chown node:node /data
USER node
EXPOSE 8080
HEALTHCHECK --interval=30s --timeout=5s --start-period=10s --retries=3 \
  CMD ["node", "-e", "fetch('http://127.0.0.1:8080/healthz').then(r=>process.exit(r.ok?0:1),()=>process.exit(1))"]
CMD ["node", "server.mjs"]
