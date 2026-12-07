using Frtbox.Backend;

// Not the dedicated server, which needs no SDL (its frame pacing sleeps on the core backend's DelayPrecise)
[assembly: BackendModule( HostMode.Client | HostMode.Editor | HostMode.Tool | HostMode.Test )]
