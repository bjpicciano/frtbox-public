using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;

namespace Frtbox.Backend;

internal static class Runtime
{
	private static readonly object Sync = new();
	private static readonly List<BindingSet> sets = [];
	private static readonly Dictionary<Type, object> providers = [];
	private static Assembly[] modules;
	private static bool exitHooked;

	[ThreadStatic] private static bool logging;
	private static Sandbox.Diagnostics.Logger logger;

	public static IReadOnlyList<BindingSet> Sets
	{
		get { lock ( Sync ) return sets.ToArray(); }
	}

	public static HostMode Mode { get; } = ReadMode();

	// Missing-call reports and unimplemented-member logs are for whoever works on the engine, not for a player's log
	public static bool PlayersBuild { get; } = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name is "frtbox-standalone" or "frtbox-standalone-server"
		&& string.IsNullOrEmpty( Environment.GetEnvironmentVariable( "FRTBOX_REPORT_DIR" ) );

	private static HostMode ReadMode()
	{
		var text = AppContext.GetData( "Frtbox.Backend.Mode" ) as string ?? Environment.GetEnvironmentVariable( "FRTBOX_BACKEND_MODE" );
		return Enum.TryParse<HostMode>( text, true, out var mode ) && mode != 0 ? mode : HostMode.Client;
	}

	public static Assembly[] Modules
	{
		get
		{
			lock ( Sync ) return modules ??= FindModules();
		}
	}

	internal static IEnumerable<string> ModuleFolders()
	{
		var core = Path.GetDirectoryName( typeof( Runtime ).Assembly.Location );
		if ( !string.IsNullOrEmpty( core ) ) yield return core;

		var game = Frtbox.EngineLocation.InProcess();
		if ( !string.IsNullOrEmpty( game ) ) yield return Path.Combine( game, "bin", "managed" );
		yield return Path.Combine( Environment.CurrentDirectory, "bin", "managed" );
	}

	private static Assembly[] FindModules()
	{
		var core = typeof( Runtime ).Assembly;
		var found = new List<Assembly> { core };

		var excluded = (Environment.GetEnvironmentVariable( "FRTBOX_BACKEND_EXCLUDE" ) ?? "")
			.Split( ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries )
			.ToHashSet( StringComparer.OrdinalIgnoreCase );

		var files = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var folder in ModuleFolders().Select( Path.GetFullPath ).Distinct( StringComparer.OrdinalIgnoreCase ) )
		{
			if ( !Directory.Exists( folder ) ) continue;

			foreach ( var file in Directory.GetFiles( folder, "Frtbox.Backend.*.dll" ) )
			{
				files.TryAdd( Path.GetFileNameWithoutExtension( file ), file );
			}
		}

		foreach ( var (name, file) in files.OrderBy( x => x.Key, StringComparer.Ordinal ) )
		{
			if ( excluded.Contains( name ) ) continue;

			// Decided from metadata, so a host never loads a module it doesn't serve, nor that module's dependencies
			if ( (ReadModes( file ) & Mode) == 0 ) continue;

			Assembly module;
			try
			{
				module = Assembly.Load( new AssemblyName( name ) );
			}
			catch ( FileNotFoundException )
			{
				module = Assembly.LoadFrom( file );
			}

			found.Add( module );
		}

		return [.. found];
	}

	// No attribute, or an unreadable file (which then fails to load visibly), means every host
	internal static HostMode ReadModes( string file )
	{
		try
		{
			using var stream = File.OpenRead( file );
			using var pe = new System.Reflection.PortableExecutable.PEReader( stream );
			var reader = pe.GetMetadataReader();

			foreach ( var handle in reader.GetAssemblyDefinition().GetCustomAttributes() )
			{
				var attribute = reader.GetCustomAttribute( handle );
				if ( attribute.Constructor.Kind != System.Reflection.Metadata.HandleKind.MemberReference ) continue;

				var ctor = reader.GetMemberReference( (System.Reflection.Metadata.MemberReferenceHandle)attribute.Constructor );
				if ( ctor.Parent.Kind != System.Reflection.Metadata.HandleKind.TypeReference ) continue;

				var type = reader.GetTypeReference( (System.Reflection.Metadata.TypeReferenceHandle)ctor.Parent );
				if ( reader.GetString( type.Name ) != nameof( BackendModuleAttribute ) || reader.GetString( type.Namespace ) != typeof( BackendModuleAttribute ).Namespace ) continue;

				var value = reader.GetBlobReader( attribute.Value );
				value.ReadUInt16(); // prolog
				return (HostMode)value.ReadInt32();
			}
		}
		catch ( Exception e ) when ( e is IOException or BadImageFormatException or InvalidOperationException )
		{
			Log( $"couldn't read {file}'s module attribute: {e.Message}" );
		}

		return HostMode.All;
	}

	public static void Attach( BindingSet set )
	{
		lock ( Sync )
		{
			sets.RemoveAll( x => x.Ident == set.Ident );
			sets.Add( set );
			RouteProviders( set );

			if ( !exitHooked )
			{
				exitHooked = true;
				_ = Reports.Directory;
				// Teardowns still in their grace period are left alone at exit: another thread may be inside them
				AppDomain.CurrentDomain.ProcessExit += ( _, _ ) => { DeferredFree.Drain( false ); Reports.WriteAll(); };
			}
		}
	}

	private static readonly HashSet<Assembly> modulesStarted = [];

	public static void Started( BindingSet set )
	{
		Assembly[] start;
		lock ( Sync )
		{
			start = [.. Modules.Append( ContractAssembly( set ) ).Where( x => x is not null && modulesStarted.Add( x ) )];
		}

		InitializeModules( start );
	}

	private static Assembly ContractAssembly( BindingSet set ) => set is { Bindings.Length: > 0 } ? set.Bindings[0].Interface.Assembly : null;

	internal static IEnumerable<Assembly> SearchedAssemblies( BindingSet set )
	{
		var contract = ContractAssembly( set );
		return contract is null || Modules.Contains( contract ) ? Modules : Modules.Append( contract );
	}

	public static void Detach( BindingSet set )
	{
		DeferredFree.Drain( false );
		Reports.WriteAll();
	}

	private static void InitializeModules( IEnumerable<Assembly> assemblies )
	{
		foreach ( var type in InitializationOrder( [.. assemblies] ).SelectMany( m => LoadableTypes( m ).OrderBy( t => t.FullName, StringComparer.Ordinal ) ) )
		{
			if ( !type.IsClass || type.IsAbstract || !typeof( IBackendModule ).IsAssignableFrom( type ) ) continue;

			try
			{
				((IBackendModule)Activator.CreateInstance( type, nonPublic: true )).Initialize();
			}
			catch ( Exception e )
			{
				Log( $"{type.FullName}.Initialize threw {e}" );
				if ( BindingSet.Strict ) throw;
			}
		}
	}

	internal static IReadOnlyList<Assembly> InitializationOrder( IReadOnlyList<Assembly> modules )
	{
		var byName = modules.ToDictionary( m => m.GetName().Name, StringComparer.OrdinalIgnoreCase );
		var ordered = new List<Assembly>();
		var visiting = new HashSet<Assembly>();

		void Visit( Assembly module )
		{
			if ( ordered.Contains( module ) || !visiting.Add( module ) ) return;

			foreach ( var reference in module.GetReferencedAssemblies().Select( r => r.Name ).Order( StringComparer.Ordinal ) )
			{
				if ( byName.TryGetValue( reference, out var dependency ) ) Visit( dependency );
			}

			ordered.Add( module );
		}

		foreach ( var module in modules ) Visit( module );
		return ordered;
	}

	private static object Provider( Type type )
	{
		if ( !providers.TryGetValue( type, out var p ) )
		{
			try
			{
				p = Activator.CreateInstance( type, nonPublic: true );
			}
			catch ( TargetInvocationException e )
			{
				throw new InvalidOperationException( $"Provider {type.FullName}'s constructor threw. Providers are created while the function tables are being filled, so a constructor must not call bindings: do that in an IBackendModule's Initialize.", e.InnerException );
			}

			providers[type] = p;
		}

		return p;
	}

	internal static IEnumerable<Type> ProviderTypes( BindingSet set = null )
	{
		foreach ( var type in SearchedAssemblies( set ).SelectMany( LoadableTypes ) )
		{
			if ( !type.IsClass || type.IsAbstract || type.ContainsGenericParameters ) continue;
			if ( !typeof( INativeStatic ).IsAssignableFrom( type ) ) continue;
			if ( type.GetConstructor( BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, Type.EmptyTypes ) == null ) continue;

			// The generated stubs serve everything nobody implements; they are installed by Bind itself
			if ( IsGeneratedStub( type ) ) continue;

			yield return type;
		}
	}

	private static bool IsGeneratedStub( Type type ) =>
		type.Name.EndsWith( "_Stub", StringComparison.Ordinal )
		&& type.DeclaringType?.GetField( "Set", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public )?.FieldType == typeof( BindingSet );

	private static readonly HashSet<Assembly> reportedLoadFailures = [];

	// Routing providers and starting modules both walk every module's types
	private static readonly System.Collections.Concurrent.ConcurrentDictionary<Assembly, Type[]> loadableTypes = new();

	internal static IEnumerable<Type> LoadableTypes( Assembly a ) => loadableTypes.TryGetValue( a, out var known ) ? known : loadableTypes.GetOrAdd( a, ReadLoadableTypes( a ) );

	private static Type[] ReadLoadableTypes( Assembly a )
	{
		try
		{
			return a.GetTypes();
		}
		catch ( ReflectionTypeLoadException e )
		{
			bool first;
			lock ( reportedLoadFailures ) first = reportedLoadFailures.Add( a );

			var causes = string.Join( "; ", e.LoaderExceptions.Where( x => x != null ).Select( x => x.Message ).Distinct().Take( 5 ) );
			if ( first ) Log( $"{a.GetName().Name}: some types failed to load and are ignored: {causes}" );
			if ( BindingSet.Strict ) throw new InvalidOperationException( $"{a.GetName().Name}: types failed to load: {causes}", e );

			return [.. e.Types.Where( t => t != null )];
		}
	}

	private static void RouteProviders( BindingSet set )
	{
		var interfaces = set.Bindings.Where( b => b.IsStatic ).Select( b => b.Interface ).ToHashSet();
		var chosen = new Dictionary<int, (Type type, int priority)>();

		foreach ( var type in ProviderTypes( set ).OrderBy( t => t.FullName, StringComparer.Ordinal ) )
		{
			int priority = type.GetCustomAttribute<ProviderAttribute>()?.Priority ?? 0;

			foreach ( var iface in type.GetInterfaces().Where( interfaces.Contains ) )
			{
				foreach ( var id in ImplementedBindings( type, iface ) )
				{
					if ( chosen.TryGetValue( id, out var other ) )
					{
						if ( other.priority > priority ) continue;
						if ( other.priority == priority )
						{
							var message = $"{set.Bindings[id].Name} is implemented by both {other.type.FullName} and {type.FullName} at priority {priority}; using {other.type.FullName}. Give one a [Provider] priority.";
							if ( BindingSet.Strict ) throw new InvalidOperationException( message );
							Log( message );
							continue;
						}
					}

					chosen[id] = (type, priority);
				}
			}
		}

		foreach ( var (id, (type, _)) in chosen )
		{
			set.Providers[id] = Provider( type );
		}
	}

	internal static IEnumerable<int> ImplementedBindings( Type type, Type iface )
	{
		var map = type.GetInterfaceMap( iface );
		for ( int i = 0; i < map.InterfaceMethods.Length; i++ )
		{
			var target = map.TargetMethods[i];
			if ( target == null || target.DeclaringType == null || target.DeclaringType.IsInterface ) continue;

			var binding = map.InterfaceMethods[i].GetCustomAttribute<BindingAttribute>();
			if ( binding != null ) yield return binding.Id;
		}
	}

	// Guarded: logging may itself call into the backend
	internal static void Log( string message ) => Log( message, false );

	internal static void Diagnostic( string message ) => Log( message, true );

	static void Log( string message, bool diagnostic )
	{
		if ( logging ) return;

		logging = true;
		try
		{
			logger ??= new Sandbox.Diagnostics.Logger( "Backend" );
			if ( diagnostic ) Frtbox.EngineDiagnostics.Warning( logger, message );
			else logger.Warning( $"{message}" );
		}
		catch
		{
			// Too early for logging; the reports still have it
		}
		finally
		{
			logging = false;
		}
	}
}
