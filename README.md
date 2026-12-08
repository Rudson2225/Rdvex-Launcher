# Rdvex Launcher

Cross-platform Minecraft modpack launcher.

| Linux | Windows | macOS |
|-------|---------|-------|
| AppImage, .deb | .exe (NSIS) | .dmg |

## Features

- Multi-instance — rode 3+ modpacks simultâneos
- Import `.mrpack` / `.mmcpack`
- Java auto-detection (8, 17, 21)
- Resume de download com ETag
- PID lock — não mata processo de outro launcher
- CLI headless — `rdvex --check-java`, `rdvex --list-instances`, `rdvex --install <url|arquivo>`, `rdvex --launch <instance-id>`
- Code signing scripts (GPG, signtool, codesign)

## Interface

<img src="docs/screenshot.png" width="100%" alt="Rdvex Launcher com o layout Prism">

O layout Prism concentra a tela inicial em uma única página:

- **Toolbar** de 44 px com menu, adicionar modpack, configurações, conta e a marca RDVEX.
- **Notícias** do Modrinth e **servidores** curados com status, jogadores, versão e ping.
- **Instâncias** em cards de 120×140; a instância selecionada libera a **widebar** lateral de 80 px com Jogar, Parar, Editar, Copiar, Abrir e Excluir.
- **Barra de status** de 28 px com instância selecionada, Java e versão.
- **Shell de 3 colunas** (sidebar, conteúdo e painel de detalhes) com modal **Nova Instância** para criar uma instância.
- **Configurações** em modal, com memória, runtime de Java e diretório de dados.

Tema dark fixo com destaque verde.

## Architecture

- .NET 10, Avalonia UI
- DI + adapters por plataforma (Linux/Windows/macOS)
- 742 tests, CI verde (3 SOs + VM test)

## Run

```bash
dotnet run --project apps/launcher/Rdvex.Launcher.Desktop
```

## Rust launcher

CLI headless em Rust (subconjunto do launcher .NET):

```bash
cargo build --release --manifest-path apps/launcher-rust/Cargo.toml
# binário: apps/launcher-rust/target/release/rdvex-rust

rdvex-rust check-java
rdvex-rust list
rdvex-rust launch <instance-id> [--min-mem MB] [--max-mem MB] [--java PATH] [--arg ARG]
rdvex-rust stop <instance-id>
rdvex-rust --data-dir /caminho/dados <comando>
```

Suíte Rust com 42 testes; o binário release tem ~1,1 MB.
