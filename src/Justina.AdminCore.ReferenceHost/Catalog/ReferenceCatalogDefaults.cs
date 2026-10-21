namespace Justina.AdminCore.ReferenceHost.Catalog;

public static class ReferenceCatalogDefaults
{
    public static ReferenceCatalog Create() => new(
        SchemaVersion: 1,
        HostKey: "justina-reference",
        HostName: "Justina · Host de referência",
        Modules:
        [
            new ReferenceModule(
                Key: "workspace",
                Label: "Espaço de trabalho",
                Resources:
                [
                    new ReferenceResource("overview", "Visão geral", ["view"]),
                    new ReferenceResource("partners", "Parceiros", ["view", "manage"]),
                    new ReferenceResource("contacts", "Contatos", ["view", "manage"])
                ]),
            new ReferenceModule(
                Key: "access",
                Label: "Acesso",
                Resources:
                [
                    new ReferenceResource("levels", "Níveis de acesso", ["view", "manage"]),
                    new ReferenceResource("permissions", "Permissões", ["view", "manage", "authorize"])
                ])
        ],
        Menus:
        [
            new ReferenceMenu("workspace", "Espaço de trabalho", "workspace"),
            new ReferenceMenu("access", "Acesso", "access")
        ],
        Actions:
        [
            new ReferenceAction("view", "Consultar"),
            new ReferenceAction("manage", "Gerenciar"),
            new ReferenceAction("authorize", "Autorizar")
        ]);
}
