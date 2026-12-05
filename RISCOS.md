# RISCOS — Vulnerabilidades de dependências (Rdvex)

**Data da verificação:** 2026-12-04
**Escopo:** `Rdvex.sln` (10 projetos), varredura com `dotnet list Rdvex.sln package --vulnerable --include-transitive`
**Estado:** todas as vulnerabilidades encontradas foram corrigidas. Nenhum risco aberto.

## Vulnerabilidades encontradas

Ambos os pacotes entravam como dependências **transitivas** de
`Microsoft.AspNetCore.Authentication.JwtBearer` 10.0.12 → `Microsoft.IdentityModel.*` 8.19.2.

| Pacote | Versão vulnerável | CVE | GHSA | Severidade | Corrigido em | Status |
|---|---|---|---|---|---|---|
| System.Security.Cryptography.Xml | 10.0.12 | CVE-2026-96958 | GHSA-r955-8q5j-3h83 | Alta | 10.0.13 | Corrigido (10.0.15) |
| System.Security.Cryptography.Xml | 10.0.12 | CVE-2026-96960 | GHSA-7hqp-7c5m-4vq6 | Alta | 10.0.13 | Corrigido (10.0.15) |
| System.Security.Cryptography.Xml | 10.0.12 | CVE-2026-96959 | GHSA-c399-9853-6jmj | Alta | 10.0.13 | Corrigido (10.0.15) |
| System.Security.Cryptography.Pkcs | 10.0.12 | CVE-2026-84008 | GHSA-846f-f764-76mx | Alta | 10.0.13 | Corrigido (10.0.15) |
| System.Security.Cryptography.Pkcs | 10.0.12 | CVE-2026-70162 | GHSA-2fmv-rv2c-59x7 | Moderada | 10.0.13 | Corrigido (10.0.15) |

Todas são advisories de **Denial of Service** do .NET.

## Decisão

- Existia patch estável: **10.0.13** (primeira versão corrigida). Optou-se por **10.0.15**,
  o estável mais recente da faixa 10.0.x no NuGet na data da verificação.
- Aplicado como *transitive pin* central em `Directory.Packages.props`, aproveitando
  `CentralPackageTransitivePinningEnabled=true` já configurado em `Directory.Build.props`:

  ```xml
  <PackageVersion Include="System.Security.Cryptography.Pkcs" Version="10.0.15" />
  <PackageVersion Include="System.Security.Cryptography.Xml" Version="10.0.15" />
  ```

- Nenhuma alteração de código de produção; nenhum `.csproj` precisou ser tocado.
- Build `dotnet build Rdvex.sln -c Release`: **0 erros** (15 warnings pré-existentes de
  analyzers/MVVM Toolkit, não relacionados a este bump).

## Evidência pós-correção

`dotnet list Rdvex.sln package --vulnerable --include-transitive` → todos os 10 projetos:
*"não tem nenhum pacote vulnerável, considerando as fontes atuais"*.

## Riscos residuais / plano

- O piso de versão vem do `JwtBearer` 10.0.12. Ao subir o `JwtBearer`/`IdentityModel`,
  revisar se o pin central ainda é necessário e se não conflita com a versão exigida.
- Repetir a varredura `--vulnerable --include-transitive` a cada atualização de dependências
  ou pelo menos a cada ciclo de release.
