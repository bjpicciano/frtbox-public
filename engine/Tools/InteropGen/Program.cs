using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

namespace Facepunch.InteropGen;

/// <summary>
/// Entry point for the interop generator, invoked by the build (Tools/SboxBuild). Reads a manifest of
/// .def files and turns each into its managed (.cs) and native (.cpp/.h) bindings.
/// </summary>
public static class Program
{
	/// <summary>
	/// Build one .def file and write its managed output (and, unless <paramref name="skipNative"/>, its
	/// native header and source), logging how long it took.
	/// </summary>
	public static bool ProcessDefinitionFile( string filename, bool skipNative )
	{
		return ProcessDefinitionFile( new InteropPipeline(), filename, skipNative, null );
	}

	internal static bool ProcessDefinitionFile( InteropPipeline pipeline, string filename, bool skipNative, BackendConfig config )
	{
		using ( Log.Group( ConsoleColor.Green, $"{System.IO.Path.GetFileName( filename )}" ) )
		{
			Stopwatch sw = Stopwatch.StartNew();

			try
			{
				Definition definitions = pipeline.Build( filename );
				ApplyRoutes( definitions, config );

				ManagedWriter managedWriter = new( definitions, definitions.SaveFileCs );
				managedWriter.Generate();
				managedWriter.SaveToFile( definitions.SaveFileCs );

				if ( definitions.Route.IsManaged )
				{
					string output = System.IO.Path.GetFullPath( System.IO.Path.Combine( config.Directory, definitions.Route.Output ) );
					BackendWriter backendWriter = new( definitions, output );
					backendWriter.Generate();
					backendWriter.SaveToFile( output );
				}
				else if ( !skipNative )
				{
					NativeHeaderWriter nativeHeaderWriter = new( definitions, definitions.SaveFileCppH );
					nativeHeaderWriter.Generate();
					nativeHeaderWriter.SaveToFile( definitions.SaveFileCppH );

					NativeWriter nativeWriter = new( definitions, definitions.SaveFileCpp );
					nativeWriter.Generate();
					nativeWriter.SaveToFile( definitions.SaveFileCpp );
				}

				Log.Completion( $"Done in {sw.Elapsed.TotalSeconds:0.00}s", true );
				return true;
			}
			catch ( Exception e )
			{
				Log.Completion( $"Error: {e}", false );
				return false;
			}
		}
	}

	public static bool ProcessQtDefinitionFile( string filename, string bindingsJson, string outputDirectory )
	{
		using ( Log.Group( ConsoleColor.Green, $"{System.IO.Path.GetFileName( filename )} (qt)" ) )
		{
			Stopwatch sw = Stopwatch.StartNew();

			try
			{
				Definition definitions = new InteropPipeline().Build( filename );
				QtTarget target = QtTarget.Load( bindingsJson );

				ManagedWriter managedWriter = new( definitions, definitions.SaveFileCs );
				managedWriter.Generate();
				managedWriter.SaveToFile( definitions.SaveFileCs );

				System.IO.Directory.CreateDirectory( outputDirectory );
				string header = System.IO.Path.Combine( System.IO.Path.GetFullPath( outputDirectory ), System.IO.Path.GetFileName( definitions.SaveFileCppH ) );
				string source = System.IO.Path.Combine( System.IO.Path.GetFullPath( outputDirectory ), System.IO.Path.GetFileName( definitions.SaveFileCpp ) );

				QtNativeHeaderWriter headerWriter = new( definitions, header, target );
				headerWriter.Generate();
				headerWriter.SaveToFile( header );

				QtNativeWriter nativeWriter = new( definitions, source, target );
				nativeWriter.Generate();
				nativeWriter.SaveToFile( source );

				Log.Completion( $"Done in {sw.Elapsed.TotalSeconds:0.00}s", true );
				return true;
			}
			catch ( Exception e )
			{
				Log.Completion( $"Error: {e}", false );
				return false;
			}
		}
	}

	private static void ApplyRoutes( Definition definition, BackendConfig config )
	{
		if ( config == null )
		{
			return;
		}

		definition.Route = config.For( definition.Ident );

		foreach ( Definition d in definition.IncludedDefinitions.Concat( definition.SkipAll ) )
		{
			ApplyRoutes( d, config );
		}
	}

	/// <summary>
	/// The tool's entry point. Reads manifest.def in the given directory and processes every listed
	/// .def file in parallel. Reports failure if the manifest is missing or any definition fails.
	/// Progress callbacks are serialized and count completed definitions, including failures.
	/// </summary>
	public static bool ProcessManifest( string directory, bool skipNative = false, Action<int, int> progress = null )
	{
		string filename = System.IO.Path.Combine( directory, "manifest.def" );
		if ( !System.IO.File.Exists( filename ) )
		{
			Log.Warning( $"Manifest not found: {filename}" );
			return false;
		}

		BackendConfig config = BackendConfig.Load( directory );

		var paths = System.IO.File.ReadAllLines( filename )
			.Select( line => line.Trim() )
			.Where( line => line.EndsWith( ".def" ) )
			.Select( line => System.IO.Path.Combine( directory, line ) )
			.ToArray();
		List<Task<bool>> tasks = [];
		var pipeline = new InteropPipeline();
		var progressLock = new object();
		var completed = 0;
		progress?.Invoke( completed, paths.Length );

		foreach ( string path in paths )
		{
			tasks.Add( Task.Run( () =>
			{
				var success = ProcessDefinitionFile( pipeline, path, skipNative, config );
				lock ( progressLock )
				{
					progress?.Invoke( ++completed, paths.Length );
				}
				return success;
			} ) );
		}

		Task.WaitAll( tasks.ToArray() );
		return tasks.All( task => task.Result );
	}
}
