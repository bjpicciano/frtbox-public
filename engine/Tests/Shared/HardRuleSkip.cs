// The test step accepts a hard-rule test ending Inconclusive only with one of these reasons, after checking itself that it holds here (engine/Tools/SboxBuild/Frtbox/HardRules.cs).
public static class HardRuleSkip
{
	public const string NotWindows = "hard rule does not apply: not Windows";

	public const string NoSteamShaderCache = "hard rule does not apply: no Steam shader cache on this machine";
}
