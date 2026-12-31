# syntax=docker/dockerfile:1
# Supply a reviewed immutable Linux toolchain image per target (tools/build/README.md).
ARG TOOLCHAIN
FROM ${TOOLCHAIN} AS common
WORKDIR /opt/ayrport
COPY tools/build/ tools/build/
ENV HOME=/tmp TMPDIR=/tmp PYTHONDONTWRITEBYTECODE=1
RUN python3 -I -c "import sys; assert sys.version_info >= (3,10)"
USER 10001:10001

FROM common AS godot
USER 0
# The format's add-on, which exports the game.
COPY spa/ayrport/vendor/ /tmp/vendor/
RUN tar -xzf /tmp/vendor/ayrport-[0-9]*.tgz --strip-components=2 package/dist/addons && test -f addons/ayrport/plugin.cfg && rm -r /tmp/vendor
USER 10001:10001
ENV XDG_DATA_HOME=/opt/ayrport/toolchain
RUN test "$(godot --version)" = '4.7.2.stable.official.ed1daf0bf' && \
    echo 'd3ee2f08cef0cf3cf6678a6355a92a8db48ccdd35cbd2e8bfd5f0e8a0b4032a0  /opt/ayrport/toolchain/godot/export_templates/4.7.2.stable/web_nothreads_release.zip' | sha256sum -c -

# The compiler of web projects and the format's command are among the web app's packages.
FROM common AS node
USER 0
COPY spa/ayrport/package.json spa/ayrport/package-lock.json spa/ayrport/
COPY spa/ayrport/vendor/ spa/ayrport/vendor/
RUN test "$(node --version)" = v24.22.3 && npm ci --ignore-scripts --no-fund --no-audit --prefix spa/ayrport
USER 10001:10001

FROM node AS web

FROM node AS play
RUN test -x "$BROWSER_EXECUTABLE"
