# StartTI API: regras do repositório

API .NET do StartTI, um orientador de carreira em tecnologia com IA. Este repositório é uma das partes do sistema,
que fica dividido em repositórios na organização:

| Repositório | Papel |
|---|---|
| `starti-api` (este) | API .NET 10 e conteúdo curado (`content/`) |
| `starti-app` | App da pessoa usuária em Expo (web e celular) |
| `starti-web` (a renomear para `starti-cms`) | CMS da curadoria em Angular |
| `starti-cms-api` | Serviço Python de conteúdo e IA; valida o mesmo JWT (ADR 0016) |
| `starti` | Plataforma: specs das sprints, ADRs, Scrum, mapa dos fluxos e o compose do sistema inteiro |

Specs, decisões de arquitetura (ADRs) e o processo ficam no repositório `starti`. Uma story que muda API e front tem
uma tarefa em cada repositório, e o contrato entre os dois é o da API.

## Estrutura

```
src/StartTI.Domain          entidades e regras de negócio puras. Não depende de nada.
src/StartTI.Application     casos de uso e interfaces (portas). Depende só do Domain.
src/StartTI.Infrastructure  serviços externos: JWT, hash de senha, leitura do conteúdo, camada de IA.
src/StartTI.Persistence     EF Core + PostgreSQL (pgvector).
src/StartTI.Api             controllers, composição de DI, configuração. Única camada que conhece todas.
src/StartTI.Messaging.RabbitMq  conexão, topologia e publicação no RabbitMQ (ADR 0018). Só ele conhece o RabbitMQ.Client.
src/StartTI.Worker          processo à parte: relay da outbox e consumidores. A API não depende dele.
tests/StartTI.UnitTests     domínio, pipeline e serviços, sem banco
tests/StartTI.Api.Tests     integração: WebApplicationFactory + Postgres real via Testcontainers (precisa de Docker)
tests/StartTI.Worker.Tests  mensageria: Postgres e RabbitMQ reais via Testcontainers (precisa de Docker)
content/                    conteúdo curado em YAML, versionado (ADR 0010)
docs/metricas/              consultas de métricas do produto, cobertas por teste
```

## Regras

- **Dependências entre camadas:** Domain ← Application ← (Infrastructure, Persistence, Messaging.RabbitMq) ← (Api, Worker). Nunca o contrário.
- **Eventos de integração** (ADR 0018): o caso de uso grava na outbox (`IOutbox`) na mesma transação; o Worker publica.
  O evento leva só ids e versões, nunca dado pessoal; o tipo tem versão (`diagnostico.concluido.v1`) e mudança que quebra é tipo novo.
- **Controller fino:** recebe a requisição, chama o caso de uso e devolve a resposta.
- **Contratos explícitos:** a API devolve records de resposta (`XxxResponse`), nunca entidades do domínio. Mudança de
  contrato que quebra um front precisa de versão nova e aviso no `starti-app` e no `starti-web`.
- **Casos de uso:** um comando ou consulta por classe (`IRequest<T>` + handler), validação em FluentValidation, erro de
  negócio como `Result`, nunca exceção. Mediador próprio em `Application/Messaging` (ADR 0006).
- **Segredos fora do git:** nada de chave, senha real ou connection string de produção em `appsettings*.json`.
- **Datas** em UTC com `DateTimeOffset`, obtidas de `TimeProvider`. **Ids** são `Guid` v7 gerados pela aplicação.
- **Banco:** snake_case. Toda mudança de modelo vem com migration; o CI falha se o modelo e as migrations divergirem.
- **Conteúdo curado:** versão publicada em `content/` não muda. Ajuste vira arquivo novo (`v2.yaml`).
- **Autenticação:** na web, token de renovação só no cookie `HttpOnly` (ADR 0005). No app nativo
  (`X-StartTI-Client: native`), no corpo (ADR 0015). O perfil (`role`) vai no JWT e em `/api/me` (ADR 0016).
- **Dados sensíveis:** senha, token e cookie nunca vão para log; e-mail só mascarado. Evento de conta vai para `audit_events`.
- **Build sem avisos:** `TreatWarningsAsErrors`. Não desligue regras sem justificar no `.editorconfig`.
- **Sem dados de empregadores ou clientes.**
- **Fluxo alterado** atualiza o mapa dos fluxos (`docs/arquitetura/fluxos.md` no `starti`) na mesma tarefa.

## Como rodar

```bash
docker compose up --build          # API em :5080 e Postgres em :5432
```

Com recarga:

```bash
docker compose up -d db
dotnet run --project src/StartTI.Api   # http://localhost:5080 (aplica migrations em Development)
```

## Testes e verificações (o CI roda os mesmos)

```bash
dotnet build && dotnet test
dotnet tool restore && dotnet ef migrations has-pending-model-changes --project src/StartTI.Persistence --startup-project src/StartTI.Api
```

## Versão

`VERSION` e `Directory.Build.props` têm o mesmo número. Quando `VERSION` muda na `main`, o workflow cria a release
e publica as imagens `ghcr.io/<organização>/starti-api` e `starti-worker` (alvo `worker` do Dockerfile).
