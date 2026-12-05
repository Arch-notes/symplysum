// .NET Framework 4.8 互換のためのシム。
// record / init-only プロパティを使う側でコンパイラが
// System.Runtime.CompilerServices.IsExternalInit を求める場合に備え、
// ここで定義しておく。（ランタイムの動作には影響しない。NuGet 依存でもない。）
namespace System.Runtime.CompilerServices
{
    internal static class IsExternalInit
    {
    }
}
