# syntax=docker/dockerfile:1
# Supply a reviewed immutable Linux toolchain image per target (tools/build/README.md).
ARG TOOLCHAIN
FROM ${TOOLCHAIN} AS common
WORKDIR /opt/ayrport
COPY tools/build/ tools/build/
COPY tools/artifacts/artifact.py tools/artifacts/
COPY spa/ayrport/public/ayrport-desktop-upload.py spa/ayrport/public/
ENV HOME=/tmp TMPDIR=/tmp PYTHONDONTWRITEBYTECODE=1
RUN python3 -I -c "import sys; assert sys.version_info >= (3,10)"
USER 10001:10001

FROM common AS godot
ENV XDG_DATA_HOME=/opt/ayrport/toolchain
RUN test "$(godot --version)" = '4.7.2.stable.official.ed1daf0bf' && \
    echo 'd3ee2f08cef0cf3cf6678a6355a92a8db48ccdd35cbd2e8bfd5f0e8a0b4032a0  /opt/ayrport/toolchain/godot/export_templates/4.7.2.stable/web_nothreads_release.zip' | sha256sum -c -

FROM common AS web
USER 0
COPY spa/ayrport/package.json spa/ayrport/package-lock.json spa/ayrport/
RUN test "$(node --version)" = v24.22.3 && npm ci --ignore-scripts --no-fund --no-audit --prefix spa/ayrport
USER 10001:10001

FROM common AS smoke
USER 0
COPY test/e2e/package.json test/e2e/package-lock.json test/e2e/
RUN test "$(node --version)" = v24.22.3 && npm ci --ignore-scripts --no-fund --no-audit --prefix test/e2e
USER 10001:10001
