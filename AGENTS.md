# Justina repository instructions

## Sources of truth

- Read [the project constitution](.specify/memory/constitution.md) before changing product code or feature decisions. It defines this repository's architecture, security, testing, and .NET constraints.
- For feature work, keep `spec.md` focused on observable behavior, `plan.md` on implementation decisions, `architecture.md` on feature boundaries, and `tasks.md` on executable work. Preserve approved decisions, task IDs, and history when updating them.
- `.specify/work-management.json` identifies the configured GitHub Project. Use the configured provider integration for issue, project, and status synchronization; verify remote writes.

## Architecture and implementation

- Organize business code by feature and use case. Each Spec Kit feature must have its own `specs/<feature>/architecture.md`; follow the Vertical Slice convention referenced by the constitution.
- Keep UI and HTTP endpoints at the interaction boundary. Put business rules and persistence orchestration in the feature's application/domain code, and keep database and provider access in the host infrastructure.
- Keep `Justina.AdminCore` portable. Justina-specific policies, identity, persistence, storage, and visual tokens belong in the host and its adapters.
- Follow the constitution for the supported .NET SDK/package versions, `.slnx` solution format, persistence, security, and test runtime. Use isolated local Docker services for documented integration runs; never use production data or credentials in tests.

## Spec Kit workflow

- Before a Spec Kit operation, inspect the relevant feature artifacts, `.specify/memory/constitution.md`, and `.specify/extensions.yml` when present. Run the requested Spec Kit phase only; respect that phase's write boundaries and hooks.
- When planning or converging tasks, check existing tasks and work items first, avoid duplicates, and keep new items linked to their originating requirement and parent story. Do not mark work complete without recorded validation evidence.
- Treat external approval, tenant, pilot, and device gates as unverified until their required evidence exists. Preserve fail-closed behavior where the constitution or feature artifacts require it.
