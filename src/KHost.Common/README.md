# KHost.Common

Helpers shared by [KHost](https://github.com/riddlemd/KHost) and the plugins it loads, written over the contracts in `KHost.Abstractions`: lyrics-file readers, formatting and search helpers, plugin page results and more. It takes no dependency beyond `KHost.Abstractions`.

```
dotnet add package KHost.Common
```

- **How to write a plugin:** the [Plugins page of the KHost wiki](https://github.com/riddlemd/KHost/wiki/Plugins).
- **Manifest schema:** a plugin's `manifest.json` points editors at
  `https://raw.githubusercontent.com/riddlemd/KHost/main/src/KHost.Abstractions/Models/Plugins/manifest.schema.json`
  through its `$schema` property.
- Versioned together with `KHost.Abstractions`; take the same version of both.
- Licence: MIT.
