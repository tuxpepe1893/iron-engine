// Portions Copyright (c) 2025 Facepunch Studios Ltd. MIT License.
// Derived from Facepunch/sbox-public engine/Sandbox.Hotload/FrameworkSpecific.cs @ 28ee824 (GeneratedNameKind and
// GeneratedName: the parser for Roslyn's compiler-generated member names).

using System.Text.RegularExpressions;

#nullable disable

namespace Iron.HotReload;

/// <summary>
/// See Microsoft.CodeAnalysis.CSharp.Symbols.GeneratedNameKind
/// </summary>
internal enum GeneratedNameKind
{
    None = 0,

    // Used by EE:
    ThisProxyField = '4',
    HoistedLocalField = '5',
    DisplayClassLocalOrField = '8',
    LambdaMethod = 'b',
    LambdaDisplayClass = 'c',
    StateMachineType = 'd',
    LocalFunction = 'g', // note collision with Deprecated_InitializerLocal, however this one is only used for method names

    // Used by EnC:
    AwaiterField = 'u',
    HoistedSynthesizedLocalField = 's',

    // Currently not parsed:
    StateMachineStateField = '1',
    IteratorCurrentBackingField = '2',
    StateMachineParameterProxyField = '3',
    ReusableHoistedLocalField = '7',
    LambdaCacheField = '9',
    FixedBufferField = 'e',
    Extension = 'E',
    FileType = 'F',
    AnonymousType = 'f',
    TransparentIdentifier = 'h',
    AnonymousTypeField = 'i',
    StateMachineStateIdField = 'I',
    AnonymousTypeTypeParameter = 'j',
    AutoPropertyBackingField = 'k',
    IteratorCurrentThreadIdField = 'l',
    IteratorFinallyMethod = 'm',
    BaseMethodWrapper = 'n',
    AsyncBuilderField = 't',
    DelegateCacheContainerType = 'O',
    DynamicCallSiteContainerType = 'o',
    PrimaryConstructorParameter = 'P',
    DynamicCallSiteField = 'p',
    AsyncIteratorPromiseOfValueOrEndBackingField = 'v',
    DisposeModeField = 'w',
    CombinedTokensField = 'x',
    InlineArrayType = 'y',
    ReadOnlyListType = 'z', // last
}

/// <summary>
/// See Microsoft.CodeAnalysis.CSharp.Symbols.GeneratedNames.MakeMethodScopedSynthesizedName
/// </summary>
internal record struct GeneratedName(
    string ScopeName, GeneratedNameKind Kind,
    string Suffix,
    int Ordinal1, int Generation1,
    int Ordinal2, int Generation2,
    int TypeParameterCount )
{

    private static readonly Regex Regex =
        new Regex( @"
            ^<(?<scopeName>[^>]+)?>
            (?<kind>[a-z0-9])
            (
                __(?:(?<suffix>[A-Za-z_][A-Za-z0-9_]+)\||(?<suffix>[A-Za-z_]+))?
                (
                    (?<ordinal1>[0-9]+)(\#(?<generation1>[0-9]+))?
                    (
                        _(?<ordinal2>[0-9]+)(\#(?<generation2>[0-9]+))?
                    )?
                )?
            )?(`(?<typeParams>[0-9]+))?$
        ", RegexOptions.Compiled | RegexOptions.IgnorePatternWhitespace );

    public static bool TryParse( string value, out GeneratedName result )
    {
        var match = Regex.Match( value );

        if ( !match.Success )
        {
            result = default;
            return false;
        }

        result = new GeneratedName(
            ScopeName: match.Groups["scopeName"].Success ? match.Groups["scopeName"].Value : null,
            Kind: (GeneratedNameKind)match.Groups["kind"].Value[0],
            Suffix: match.Groups["suffix"].Success ? match.Groups["suffix"].Value : null,
            Ordinal1: match.Groups["ordinal1"].Success ? int.Parse( match.Groups["ordinal1"].Value ) : -1,
            Generation1: match.Groups["generation1"].Success ? int.Parse( match.Groups["generation1"].Value ) : -1,
            Ordinal2: match.Groups["ordinal2"].Success ? int.Parse( match.Groups["ordinal2"].Value ) : -1,
            Generation2: match.Groups["generation2"].Success ? int.Parse( match.Groups["generation2"].Value ) : -1,
            TypeParameterCount: match.Groups["typeParams"].Success ? int.Parse( match.Groups["typeParams"].Value ) : 0 );
        return true;
    }
}
