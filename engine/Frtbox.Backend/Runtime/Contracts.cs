using System;

namespace Frtbox.Backend;

internal interface INativeObject
{
}

internal interface INativeResource : INativeObject
{
	bool IsError => false;

	bool IsLoaded => true;

	Guid ResourceGuid => default;
}

internal interface INativeStatic
{
}

[AttributeUsage( AttributeTargets.Class )]
internal sealed class ProviderAttribute( int priority ) : Attribute
{
	public int Priority { get; } = priority;
}

[AttributeUsage( AttributeTargets.Method )]
internal sealed class BindingAttribute( int id ) : Attribute
{
	public int Id { get; } = id;
}

internal enum BindingKind
{
	Method,
	Getter,
	Setter,
}

internal sealed record BindingInfo( int Id, string Class, string Member, BindingKind Kind, Type Interface, string Source, string Group, bool HasNativeBody, string Signature = "" )
{
	public string Name => Kind switch
	{
		BindingKind.Getter => $"{Class}.{Member} (get)",
		BindingKind.Setter => $"{Class}.{Member} (set)",
		_ => string.IsNullOrEmpty( Signature ) ? $"{Class}.{Member}" : $"{Class}.{Member}({Signature})"
	};

	public bool IsStatic => typeof( INativeStatic ).IsAssignableFrom( Interface );
}

internal interface IBackendModule
{
	void Initialize();
}

[Flags]
internal enum HostMode
{
	Client = 1,
	Server = 2,
	Editor = 4,
	Tool = 8,
	Test = 16,
	All = Client | Server | Editor | Tool | Test,
}

[AttributeUsage( AttributeTargets.Assembly )]
internal sealed class BackendModuleAttribute( HostMode modes ) : Attribute
{
	public HostMode Modes { get; } = modes;
}
