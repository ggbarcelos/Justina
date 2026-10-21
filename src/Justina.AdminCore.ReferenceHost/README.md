# Justina AdminCore Reference Host

Run the independent host with:

```sh
dotnet run --project src/Justina.AdminCore.ReferenceHost/Justina.AdminCore.ReferenceHost.csproj
```

The host owns its versioned module/action/menu catalog, JSON persistence, and CSS design tokens. Set `ReferenceHost__CatalogPath` to store the catalog at a different path. The shared administration UI is composed here without moving host data or appearance into `Justina.AdminCore`.
