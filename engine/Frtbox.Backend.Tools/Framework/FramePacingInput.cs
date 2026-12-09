using System;
using System.Runtime.InteropServices;

namespace Frtbox.Backend.Tools.Framework;

internal static unsafe class FramePacingInput
{
	static delegate* unmanaged< int > inputPending;

	internal static void Install( IntPtr glue )
	{
		if ( !NativeLibrary.TryGetExport( glue, "frtbox_qtglue_input_pending", out var pending ) ) return;

		inputPending = (delegate* unmanaged< int >)pending;
		Frtbox.FramePacing.InputPending = static () => inputPending() != 0;
	}

	internal static void Uninstall()
	{
		Frtbox.FramePacing.InputPending = null;
	}
}
