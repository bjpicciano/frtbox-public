using Frtbox.Backend;

// Every host loads a project's resources: the dedicated server too, for collision and metadata.
[assembly: BackendModule( HostMode.All )]
