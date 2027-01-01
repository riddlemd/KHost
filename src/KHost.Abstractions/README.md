# KHost.Abstractions

The contracts a [KHost](https://github.com/riddlemd/KHost) plugin is built against: the service interfaces, extension points, messages and models the host and its plugins share. This package holds data and contracts only; helpers over them are in `KHost.Common`.

```
dotnet add package KHost.Abstractions
```

- **How to write a plugin:** the [Plugins page of the KHost wiki](https://github.com/riddlemd/KHost/wiki/Plugins).
- **Manifest schema:** a plugin's `manifest.json` points editors at
  `https://raw.githubusercontent.com/riddlemd/KHost/main/src/KHost.Abstractions/Models/Plugins/manifest.schema.json`
  through its `$schema` property.
- **Versions:** the package version is the contracts version, and a host runs a plugin built on the same major version and no newer than the host's own. A new minor adds, a new major breaks.
- Licence: MIT.
