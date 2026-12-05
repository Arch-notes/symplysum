// .NET Framework 4.8 互換のためのシム。
// record / init-only プロパティはコンパイラ機能で、LangVersion latest なら
// net48 向けでもコンパイルできる。ただしコンパイラは
// System.Runtime.CompilerServices.IsExternalInit という型を
// コンパイル対象アセンブリ内に求めるため、ここで定義しておく。
// （ランタイムの動作には影響しない。NuGet 依存でもない。）
namespace System.Runtime.CompilerServices
{
    internal static class IsExternalInit
    {
    }

    // required メンバを使うためのシム（net48 には標準で無い）
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
    internal sealed class RequiredMemberAttribute : Attribute
    {
    }

    [AttributeUsage(AttributeTargets.All, AllowMultiple = true, Inherited = false)]
    internal sealed class CompilerFeatureRequiredAttribute : Attribute
    {
        public CompilerFeatureRequiredAttribute(string featureName) => FeatureName = featureName;
        public string FeatureName { get; }
        public bool IsOptional { get; set; }
    }
}
