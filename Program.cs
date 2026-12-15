using Ignis.Plugin.DevToolbox;

// The SDK type by its full name, so that a project named like it (PluginHost) still builds.
await global::Ignis.Plugins.Sdk.PluginHost.RunAsync(new Ignis_Plugin_DevToolboxQueryHandler());
