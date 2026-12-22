# Disposable install tests only. Fail if a dependency pulls in system ICU.
FROM debian:13-slim
RUN apt-get update && apt-get install -y --no-install-recommends \
    ca-certificates curl python3 libstdc++6 zlib1g libssl3t64 util-linux sudo && \
    test -z "$(find /usr/lib -name 'libicu*.so*' -print -quit)" && \
    useradd -m review && echo 'review ALL=(ALL) NOPASSWD: ALL' > /etc/sudoers.d/review
