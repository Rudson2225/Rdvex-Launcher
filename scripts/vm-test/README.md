# vm-test: instalação em Ubuntu 22.04 limpo

Testa o `.deb` do launcher num container Ubuntu 22.04 **headless** (sem X, sem
`DISPLAY`, sem GUI): instala o pacote pelo `apt` e executa o contrato do CLI
`rdvex`.

## Rodando localmente

Pré-requisito: Docker com daemon ativo.

```bash
dotnet publish apps/launcher/Rdvex.Launcher.Desktop/Rdvex.Launcher.Desktop.csproj \
  -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true -o artifacts/linux-x64

VERSION=0.1.0 bash scripts/package/linux-deb.sh artifacts/linux-x64 artifacts
cp artifacts/Rdvex-Launcher-*-linux-amd64.deb scripts/vm-test/

docker build --build-arg DEB="$(basename artifacts/Rdvex-Launcher-*-linux-amd64.deb)" \
  -t rdvex-vm-test scripts/vm-test
docker run --rm rdvex-vm-test

rm scripts/vm-test/*.deb   # não precisa ficar no repo
```

O `--build-arg DEB` é o nome do arquivo dentro de `scripts/vm-test/`, que é o
contexto do build. O `.deb` está no `.gitignore`.

## O que cobre

- instalação do `.deb` via `apt` e resolução das dependências do `control`;
- `rdvex --check-java` encontra o OpenJDK 17 headless (exit 0);
- `rdvex --list-instances` devolve um array JSON válido;
- `rdvex --help` produz saída (quando existe);
- `/usr/bin/rdvex` e `/usr/bin/rdvex-launcher` são executáveis.

## O que não cobre

- GUI/Avalonia: janela, renderização e áudio não são exercitados;
- rede em runtime: nada de Mojang, login ou atualização é baixado;
- `--install` / `--launch` de verdade (precisam de um pack e de rede);
- ambiente desktop real (X11/Wayland, atalhos, ícone no menu).
