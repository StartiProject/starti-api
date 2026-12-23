# StartTI API

API .NET 10 do StartTI, um orientador de carreira em tecnologia com IA: diagnóstico de perfil, recomendação de trilhas e
plano de 30 dias.

- **Arquitetura:** Clean Architecture (Domain, Application, Infrastructure, Persistence, Api), CQRS com mediador próprio,
  FluentValidation e padrão Result
- **Dados:** EF Core 10 + PostgreSQL (`jsonb`, concorrência com `xmin`, pgvector)
- **Segurança:** JWT curto com refresh token rotativo em cookie `HttpOnly`, rate limiting, logs mascarados e trilha de
  auditoria (LGPD)
- **Mensageria:** RabbitMQ com outbox e inbox próprios, um Worker à parte que calcula a recomendação de trilhas e
  envia o e-mail de recuperação de senha, com 3 novas tentativas e fila de falhas (DLQ)
- **Testes:** xUnit e Testcontainers com Postgres, RabbitMQ e Mailpit reais

Faz parte de um sistema dividido em repositórios: o app está no `starti-app`, o CMS no `starti-web`, e as specs, ADRs,
roadmap e o compose completo estão no `starti`.

## Rodando

```bash
docker compose up --build
```

API em http://localhost:5080 (`/api/system/info`, `/health/live`, `/health/ready`). Detalhes no [`CLAUDE.md`](CLAUDE.md).
