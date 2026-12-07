using Frtbox.Backend;

// Not the dedicated server, which makes no device
[assembly: BackendModule( HostMode.Client | HostMode.Editor | HostMode.Tool | HostMode.Test )]
