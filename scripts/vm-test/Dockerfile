# Teste de instalação do .deb em Ubuntu 22.04 limpo, headless (sem X/display).
# O .deb precisa estar no contexto de build (scripts/vm-test/):
#   docker build --build-arg DEB=<nome-do-arquivo>.deb -t rdvex-vm-test scripts/vm-test
FROM ubuntu:22.04

ENV DEBIAN_FRONTEND=noninteractive \
    HOME=/root

# Nome do .deb dentro do contexto de build.
ARG DEB=Rdvex-Launcher-0.1.0-linux-amd64.deb

WORKDIR /root

# python3 valida o JSON; o JRE headless é o que --check-java deve encontrar.
RUN apt-get update \
 && apt-get install -y --no-install-recommends \
      openjdk-17-jre-headless python3 ca-certificates \
 && rm -rf /var/lib/apt/lists/*

# Instalação via apt (não dpkg) para resolver as Depends do control.
COPY ${DEB} /tmp/rdvex.deb
RUN apt-get update \
 && apt-get install -y --no-install-recommends /tmp/rdvex.deb \
 && rm -rf /var/lib/apt/lists/* /tmp/rdvex.deb

# Contrato do CLI: --check-java sai 0 e imprime versão/vendor/path do Java.
RUN rdvex --check-java > /tmp/java.txt \
 && cat /tmp/java.txt \
 && grep -Eiq 'java|jdk|jre' /tmp/java.txt

# Contrato do CLI: --list-instances sai 0 e imprime um array JSON.
RUN rdvex --list-instances > /tmp/instances.json \
 && python3 -c "import json; d=json.load(open('/tmp/instances.json')); assert isinstance(d, list)"

# --help ainda não faz parte do contrato: quando existe, exige saída.
RUN if rdvex --help > /tmp/help.txt 2>&1; then \
      test -s /tmp/help.txt && cat /tmp/help.txt; \
    else \
      echo "aviso: rdvex --help exit=$? (fora do contrato)"; \
    fi

# O pacote instala os dois entrypoints em /usr/bin.
RUN test -x /usr/bin/rdvex && test -x /usr/bin/rdvex-launcher

# docker run --rm reexecuta o contrato no container final.
CMD ["/bin/bash", "-c", "set -e; rdvex --check-java; rdvex --list-instances"]
