// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Analyzers.Linter.Rules;
using Bicep.Core.Artifacts;
using Bicep.Core.Artifacts.Redirects;
using Bicep.Core.Artifacts.References;
using Bicep.Core.Artifacts.Resolution;
using Bicep.Core.Configuration;
using Bicep.Core.Diagnostics;
using Bicep.Core.Semantics;
using Bicep.Core.SourceGraph;
using Bicep.Core.Syntax;
using Bicep.Core.Text;
using Bicep.Core.TypeSystem.Types;
using Bicep.IO.Abstraction;
using Bicep.IO.InMemory;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bicep.Core.UnitTests.Artifacts.Redirects;

[TestClass]
public class ArtifactRedirectTests
{
    private const string Digest = "sha256:e207a69d02b3de40d48ede9fd208d80441a9e590a83a0bc915d46244c03310d4";

    private const string BicepConfig = """
        {
          "experimentalFeaturesEnabled": { "artifactAliasesAndRedirects": true },
          "moduleAliases": {
            "ts": {
              "specs": { "subscription": "00000000-0000-0000-0000-000000000000", "resourceGroup": "Specs-RG" }
            }
          },
          "moduleAliasesMock": {
            "br": {
              "mocked": { "mapToFilePath": "./mocks" }
            }
          },
          "artifacts": {
            "aliases": {
              "company": { "type": "oci", "registry": "contoso.azurecr.io", "repositoryPrefix": "bicep/modules" },
              "assets": { "type": "file", "path": "./assets" }
            },
            "redirects": {
              "avm::res/storage/storage-account:0.32.1": "./overrides/storage-exact.bicep",
              "avm::res/storage/storage-account:{tag}": "./overrides/storage.bicep",
              "oci:mcr.microsoft.com/bicep/avm/res/{...path}:{tag}": "./avm/res/{path}/main.bicep",
              "company::{name}:{tag}": "./company/{name}/{tag}.bicep",
              "oci:contoso.azurecr.io/bicep/modules/{name}@{algorithm}:{digest}": "./company/{name}/digest.bicep",
              "ts:00000000-0000-0000-0000-000000000000/specs-rg/{name}:{version}": "./specs/{name}.json",
              "oci:contoso.azurecr.io/extensions/foo:{tag}": "./extensions/foo.tgz",
              "company::ambiguous/{x}:1.0": "./overrides/storage.bicep",
              "company::{x}/ambiguous:1.0": "./overrides/storage.bicep",
              "company::missing/{name}:{tag}": "./missing/{name}.bicep",
              "company::directory/{name}:{tag}": "./overrides",
              "company::dots/{...path}:{tag}": "./company/{path}.bicep",
              "company::text/{name}:{tag}": "./overrides/notice.txt",
              "br/mocked:network/vnet:{tag}": "./overrides/vnet.bicep",
              "br:contoso.azurecr.io/legacy/{name}:{tag}": "./company/storage/1.0.0.bicep",
              "br:contoso.azurecr.io/duplicate:1.0": "./overrides/storage.bicep",
              "oci:contoso.azurecr.io/duplicate:1.0": "./overrides/storage.bicep",
              "company::undeclared/{name}:{tag}": "./company/{other}.bicep",
              "assets::notice.txt": "./overrides/notice.txt"
            }
          }
        }
        """;

    private static readonly string[] ExistingFiles =
    [
        "/repo/overrides/storage-exact.bicep",
        "/repo/overrides/storage.bicep",
        "/repo/overrides/vnet.bicep",
        "/repo/overrides/notice.txt",
        "/repo/avm/res/storage/storage-account/main.bicep",
        "/repo/avm/res/network/virtual-network/main.bicep",
        "/repo/company/storage/1.0.0.bicep",
        "/repo/company/storage/digest.bicep",
        "/repo/specs/vnet.json",
        "/repo/extensions/foo.tgz",
        "/repo/assets/notice.txt",
        "/repo/local.bicep",
    ];

    private static IOUri CreateUri(string path) => new("file", "", path);

    [TestMethod]
    [DataRow("", "The key must not be empty.")]
    [DataRow("avm::res/{tag", "A \"{\" must be closed by a \"}\".")]
    [DataRow("avm::res/tag}", "A \"}\" must follow a \"{\".")]
    [DataRow("avm::res/{1tag}", "\"{1tag}\" isn't a valid capture.")]
    [DataRow("avm::res/{tag\n}", "\"{tag\n}\" isn't a valid capture.")]
    [DataRow("avm::res/{}", "\"{}\" isn't a valid capture.")]
    [DataRow("avm::{name}/{name}", "The capture name \"name\" is used more than once.")]
    [DataRow("oci:{...registry}/{...path}:1.0", "A key can contain at most one multi-segment capture")]
    [DataRow("avm::res/*", "Keys are templates, not wildcards")]
    [DataRow("avm::res/storage?", "Keys are templates, not wildcards")]
    [DataRow("avm::res/[ab]", "Keys are templates, not wildcards")]
    [DataRow("./modules/{name}.bicep", "The key must be an artifact reference")]
    // Only "br" and "ts" support scheme-qualified aliases.
    [DataRow("oci/company:{name}:{tag}", "The \"oci/<alias>:\" form isn't supported.")]
    public void TryCreate_InvalidKey_ReturnsReason(string key, string expectedReason)
    {
        ArtifactRedirectKey.TryCreate(key).IsSuccess(out _, out var reason).Should().BeFalse();
        reason.Should().StartWith(expectedReason);
    }

    [TestMethod]
    [DataRow("avm::res/storage:{tag}", "avm::res/storage:1.0.0", "tag=1.0.0")]
    [DataRow("avm::res/storage:{tag}", "avm::res/storage/nested:1.0.0", null)]
    [DataRow("avm::res/{name}:{tag}", "avm::res/a/b:1.0.0", null)]
    [DataRow("oci:mcr.microsoft.com/bicep/{...path}:{tag}", "oci:mcr.microsoft.com/bicep/avm/res/a/b:1.0.0", "path=avm/res/a/b,tag=1.0.0")]
    [DataRow("oci:mcr.microsoft.com/bicep/{...path}:{tag}", "oci:mcr.microsoft.com/bicep/a@sha256:abc", null)]
    [DataRow("oci:contoso.azurecr.io/{...path}@{algorithm}:{digest}", "oci:contoso.azurecr.io/a/b@sha256:abc", "path=a/b,algorithm=sha256,digest=abc")]
    public void TryMatch_Text_CapturesSegmentsWithoutCrossingDelimiters(string keyText, string text, string? expectedCaptures)
    {
        var key = ArtifactRedirectKey.TryCreate(keyText).Unwrap();

        var captures = key.TryMatch(text);

        if (expectedCaptures is null)
        {
            captures.Should().BeNull();
        }
        else
        {
            string.Join(",", key.CaptureNames.Select(name => $"{name}={captures![name]}")).Should().Be(expectedCaptures);
        }
    }

    [TestMethod]
    [DataRow("br:CONTOSO.azurecr.io/Storage:{tag}", "oci:contoso.azurecr.io/Storage:{tag}")]
    [DataRow("oci:CONTOSO.azurecr.io/Storage:V1", "oci:contoso.azurecr.io/Storage:V1")]
    [DataRow("oci:{env}.AzureCR.io/Storage@{digest}", "oci:{env}.azurecr.io/Storage@{digest}")]
    [DataRow("br:{...path}:V1", "oci:{...path}:V1")]
    [DataRow("ts:00000000-0000-0000-0000-000000000000/Specs-RG/{Name}:V1", "ts:00000000-0000-0000-0000-000000000000/specs-rg/{Name}:v1")]
    [DataRow("ts/specs:Vnet:{version}", "ts/specs:Vnet:{version}")]
    public void TryCreate_RemoteKey_MatchTextIsWrittenLikeCanonicalIdentity(string keyText, string expectedMatchText)
    {
        ArtifactRedirectKey.TryCreate(keyText).Unwrap().MatchText.Should().Be(expectedMatchText);
    }

    [TestMethod]
    [DataRow("modules/storage.bicep", "The target \"modules/storage.bicep\" is invalid. It must be a path that starts with \"./\" or \"../\"")]
    [DataRow("/modules/storage.bicep", "must be a path that starts with \"./\" or \"../\"")]
    [DataRow("oci:contoso.azurecr.io/storage:1.0", "must be a path that starts with \"./\" or \"../\"")]
    [DataRow("./modules/{other}.bicep", "It uses \"{other}\", which the key doesn't capture.")]
    [DataRow("./modules/{...name}.bicep", "A target uses a capture as \"{name}\", without \"...\".")]
    [DataRow("./modules/{name.bicep", "A \"{\" must be closed by a \"}\".")]
    [DataRow("./modules\\{name}.bicep", "must be a relative path that uses \"/\" as the separator")]
    public void TryCreate_InvalidTarget_ReturnsReason(string target, string expectedReason)
    {
        var key = ArtifactRedirectKey.TryCreate("avm::{name}:{tag}").Unwrap();

        ArtifactRedirectTarget.TryCreate(target, key).IsSuccess(out _, out var reason).Should().BeFalse();
        reason.Should().Contain(expectedReason);
    }

    [TestMethod]
    public void TrySubstitute_CapturedDotSegments_FailsOnlyIfTargetUsesThem()
    {
        var key = ArtifactRedirectKey.TryCreate("avm::{...path}:{tag}").Unwrap();
        var usesPath = ArtifactRedirectTarget.TryCreate("../modules/{path}/{tag}.bicep", key).Unwrap();
        var ignoresPath = ArtifactRedirectTarget.TryCreate("../modules/{tag}.bicep", key).Unwrap();
        var captures = key.TryMatch("avm::a/../b:1.0");
        captures.Should().NotBeNull();

        usesPath.TrySubstitute(captures!).IsSuccess(out _, out var reason).Should().BeFalse();
        reason.Should().Be("The value \"a/../b\" captured by \"{path}\" can't be used in the target because it contains a \".\" or \"..\" segment.");
        ((string)ignoresPath.TrySubstitute(captures!).Unwrap()).Should().Be("../modules/1.0.bicep");
    }

    [TestMethod]
    // As written: an exact key wins over a capture key, and a capture key over the canonical identity.
    [DataRow("avm::res/storage/storage-account:0.32.1", "LocalArtifactReference avm::res/storage/storage-account:0.32.1 -> /repo/overrides/storage-exact.bicep [avm::res/storage/storage-account:0.32.1]")]
    [DataRow("avm::res/storage/storage-account:0.31.0", "LocalArtifactReference avm::res/storage/storage-account:0.31.0 -> /repo/overrides/storage.bicep [avm::res/storage/storage-account:{tag}]")]
    [DataRow("company::storage:1.0.0", "LocalArtifactReference company::storage:1.0.0 -> /repo/company/storage/1.0.0.bicep [company::{name}:{tag}]")]
    // Canonical identity: every preferred spelling of the same OCI artifact, with the registry lowercased.
    [DataRow("mar::avm/res/storage/storage-account:0.31.0", "LocalArtifactReference mar::avm/res/storage/storage-account:0.31.0 -> /repo/avm/res/storage/storage-account/main.bicep [oci:mcr.microsoft.com/bicep/avm/res/{...path}:{tag}]")]
    [DataRow("oci:MCR.microsoft.com/bicep/avm/res/network/virtual-network:0.7.2", "LocalArtifactReference oci:MCR.microsoft.com/bicep/avm/res/network/virtual-network:0.7.2 -> /repo/avm/res/network/virtual-network/main.bicep [oci:mcr.microsoft.com/bicep/avm/res/{...path}:{tag}]")]
    [DataRow("oci:contoso.azurecr.io/bicep/modules/storage@" + Digest, "LocalArtifactReference oci:contoso.azurecr.io/bicep/modules/storage@" + Digest + " -> /repo/company/storage/digest.bicep [oci:contoso.azurecr.io/bicep/modules/{name}@{algorithm}:{digest}]")]
    // Template Spec identities are lowercase.
    [DataRow("ts:00000000-0000-0000-0000-000000000000/Specs-RG/vnet:1.0", "LocalArtifactReference ts:00000000-0000-0000-0000-000000000000/Specs-RG/vnet:1.0 -> /repo/specs/vnet.json [ts:00000000-0000-0000-0000-000000000000/specs-rg/{name}:{version}]")]
    // Legacy spellings are redirected through canonical keys.
    [DataRow("br/public:avm/res/storage/storage-account:0.31.0", "LocalArtifactReference br/public:avm/res/storage/storage-account:0.31.0 -> /repo/avm/res/storage/storage-account/main.bicep [oci:mcr.microsoft.com/bicep/avm/res/{...path}:{tag}]")]
    [DataRow("br:mcr.microsoft.com/bicep/avm/res/network/virtual-network:0.7.2", "LocalArtifactReference br:mcr.microsoft.com/bicep/avm/res/network/virtual-network:0.7.2 -> /repo/avm/res/network/virtual-network/main.bicep [oci:mcr.microsoft.com/bicep/avm/res/{...path}:{tag}]")]
    [DataRow("ts/specs:vnet:1.0", "LocalArtifactReference ts/specs:vnet:1.0 -> /repo/specs/vnet.json [ts:00000000-0000-0000-0000-000000000000/specs-rg/{name}:{version}]")]
    // A "br:" key is the same as its "oci:" form, so it matches every spelling of the artifact.
    [DataRow("oci:contoso.azurecr.io/legacy/storage:1.0.0", "LocalArtifactReference oci:contoso.azurecr.io/legacy/storage:1.0.0 -> /repo/company/storage/1.0.0.bicep [br:contoso.azurecr.io/legacy/{name}:{tag}]")]
    [DataRow("br:contoso.azurecr.io/legacy/storage:1.0.0", "LocalArtifactReference br:contoso.azurecr.io/legacy/storage:1.0.0 -> /repo/company/storage/1.0.0.bicep [br:contoso.azurecr.io/legacy/{name}:{tag}]")]
    [DataRow("oci:contoso.azurecr.io/duplicate:1.0", "BCP471: The reference \"oci:contoso.azurecr.io/duplicate:1.0\" matches more than one redirect with the same number of literal characters: \"br:contoso.azurecr.io/duplicate:1.0\", \"oci:contoso.azurecr.io/duplicate:1.0\". Add a more specific redirect, or remove one of them.")]
    // A "br/<alias>:" key matches references written with that alias, and wins over moduleAliasesMock.
    [DataRow("br/mocked:network/vnet:1.0.0", "LocalArtifactReference br/mocked:network/vnet:1.0.0 -> /repo/overrides/vnet.bicep [br/mocked:network/vnet:{tag}]")]
    // Otherwise moduleAliasesMock applies before canonical keys, and isn't a redirect.
    [DataRow("br/mocked:network/subnet:1.0.0", "LocalArtifactReference br:network/subnet -> /repo/mocks/network/subnet.bicep")]
    // No redirect.
    [DataRow("./local.bicep", "LocalArtifactReference ./local.bicep -> /repo/local.bicep")]
    [DataRow("br:contoso.azurecr.io/bicep/modules/storage:1.0.0", "OciArtifactReference br:contoso.azurecr.io/bicep/modules/storage:1.0.0")]
    // Redirects that can't be applied.
    [DataRow("company::ambiguous/ambiguous:1.0", "BCP471: The reference \"company::ambiguous/ambiguous:1.0\" matches more than one redirect with the same number of literal characters: \"company::ambiguous/{x}:1.0\", \"company::{x}/ambiguous:1.0\". Add a more specific redirect, or remove one of them.")]
    [DataRow("company::missing/storage:1.0.0", "BCP472: The reference \"company::missing/storage:1.0.0\" is redirected by \"company::missing/{name}:{tag}\" to \"<repo>/missing/storage.bicep\", which does not exist.")]
    [DataRow("company::directory/storage:1.0.0", "BCP472: The reference \"company::directory/storage:1.0.0\" is redirected by \"company::directory/{name}:{tag}\" to \"<repo>/overrides/\", which is a directory. A redirect target must be a file.")]
    [DataRow("company::dots/../storage:1.0.0", "BCP470: The redirect \"company::dots/{...path}:{tag}\" in \"artifacts.redirects\" of the Bicep configuration \"<bicepconfig>\" is invalid. The value \"../storage\" captured by \"{path}\" can't be used in the target because it contains a \".\" or \"..\" segment.")]
    [DataRow("company::undeclared/storage:1.0.0", "BCP470: The redirect \"company::undeclared/{name}:{tag}\" in \"artifacts.redirects\" of the Bicep configuration \"<bicepconfig>\" is invalid. The target \"./company/{other}.bicep\" is invalid. It uses \"{other}\", which the key doesn't capture.")]
    [DataRow("company::text/storage:1.0.0", "BCP461: The reference \"company::text/storage:1.0.0\" is not valid. A module referenced with the \"file\" scheme, a file alias or a redirect must be a Bicep file (\".bicep\" or \".bicepparam\") or an ARM template (\".json\", \".jsonc\" or \".arm\").")]
    public void TryResolve_Module_AppliesRedirectsInPrecedenceOrder(string referenceText, string expected)
    {
        var services = Setup();

        Describe(Resolve(services, ArtifactType.Module, referenceText)).Should().Be(expected);
    }

    [TestMethod]
    public void TryResolve_Extension_RedirectsToTargetWithAnyFileExtension()
    {
        var services = Setup();

        Describe(Resolve(services, ArtifactType.Extension, "oci:contoso.azurecr.io/extensions/foo:1.0.0")).Should().Be(
            "LocalArtifactReference oci:contoso.azurecr.io/extensions/foo:1.0.0 -> /repo/extensions/foo.tgz [oci:contoso.azurecr.io/extensions/foo:{tag}]");
    }

    [TestMethod]
    [DataRow("br:CONTOSO.azurecr.io/upper/storage:1.0.0")]
    [DataRow("oci:contoso.azurecr.io/upper/storage:1.0.0")]
    public void TryResolve_KeyWithUppercaseRegistry_MatchesEverySpelling(string referenceText)
    {
        var services = Setup(BicepConfig.Replace("\"assets::notice.txt\":", "\"br:CONTOSO.azurecr.io/upper/{name}:{tag}\": \"./company/{name}/{tag}.bicep\",\n      \"assets::notice.txt\":"));

        Describe(Resolve(services, ArtifactType.Module, referenceText)).Should().Be(
            $"LocalArtifactReference {referenceText} -> /repo/company/storage/1.0.0.bicep [br:CONTOSO.azurecr.io/upper/{{name}}:{{tag}}]");
    }

    [TestMethod]
    [DataRow("ts:00000000-0000-0000-0000-000000000000/Upper-RG/vnet:1.0")]
    [DataRow("ts:00000000-0000-0000-0000-000000000000/upper-rg/VNET:1.0")]
    public void TryResolve_TemplateSpecKeyWithUppercase_MatchesEverySpelling(string referenceText)
    {
        var services = Setup(BicepConfig.Replace("\"assets::notice.txt\":", "\"ts:00000000-0000-0000-0000-000000000000/UPPER-RG/vnet:1.0\": \"./specs/vnet.json\",\n      \"assets::notice.txt\":"));

        Describe(Resolve(services, ArtifactType.Module, referenceText)).Should().Be(
            $"LocalArtifactReference {referenceText} -> /repo/specs/vnet.json [ts:00000000-0000-0000-0000-000000000000/UPPER-RG/vnet:1.0]");
    }

    [TestMethod]
    public void TryResolve_FeatureDisabled_IgnoresRedirects()
    {
        var services = Setup(BicepConfig.Replace("\"artifactAliasesAndRedirects\": true", "\"artifactAliasesAndRedirects\": false"));

        Describe(Resolve(services, ArtifactType.Module, "br/public:avm/res/storage/storage-account:0.31.0")).Should().Be(
            "OciArtifactReference br:mcr.microsoft.com/bicep/avm/res/storage/storage-account:0.31.0");
    }

    [TestMethod]
    public void TryResolve_PublishTargetResolver_NeverAppliesRedirects()
    {
        var services = Setup();

        // Publish targets are resolved without the redirect layer.
        var reference = services.GetRequiredService<IArtifactReferenceFactory>().TryCreateModuleReference(CreateUri("/repo/main.bicep"), "avm::res/storage/storage-account:0.32.1").Unwrap();

        reference.Should().BeOfType<OciArtifactReference>().Which.FullyQualifiedReference.Should().Be("br:mcr.microsoft.com/bicep/avm/res/storage/storage-account:0.32.1");
    }

    [TestMethod]
    [DataRow("""{ "avm::{bad": "./x.bicep", "oci:contoso.azurecr.io/{name}:{tag}": "./local.bicep" }""", "BCP470: The redirect \"avm::{bad\" in \"artifacts.redirects\" of the Bicep configuration \"<bicepconfig>\" is invalid. A \"{\" must be closed by a \"}\".")]
    [DataRow("""[]""", "BCP463: The \"artifacts.redirects\" property in the Bicep configuration \"<bicepconfig>\" is invalid. The value must be an object.")]
    public void Compile_InvalidRedirectsSectionOrKey_ReportsOneErrorPerFileAndKeepsValidRedirects(string redirects, string expected)
    {
        var model = Compile(
            """
            module redirected 'oci:contoso.azurecr.io/storage:1.0.0' = { name: 'redirected' }
            module remote 'oci:other.azurecr.io/storage:1.0.0' = { name: 'remote' }
            """,
            $$"""
            {
              "experimentalFeaturesEnabled": { "artifactAliasesAndRedirects": true },
              "artifacts": { "redirects": {{redirects}} }
            }
            """);

        // The error is reported once, at the start of the file, and fails the build; references keep resolving.
        var errors = model.GetAllDiagnostics().Where(x => x.Code is "BCP463" or "BCP470").ToArray();
        errors.Should().ContainSingle().Which.Span.Position.Should().Be(0);
        Describe(errors[0]).Should().Be(expected);
        model.HasErrors().Should().BeTrue();

        var dependencies = model.SourceFile.ProgramSyntax.Declarations.OfType<ModuleDeclarationSyntax>().Select(x => model.SourceFileGrouping.ArtifactLookup[x]).ToArray();
        dependencies[1].Reference.Should().BeOfType<OciArtifactReference>();
        (dependencies[0].Redirect is not null).Should().Be(redirects.Contains("{name}"));
    }

    [TestMethod]
    public void TryResolve_InheritedRedirect_ResolvesTargetRelativeToDeclaringConfiguration()
    {
        var services = Setup(
            """
            {
              "extends": "../shared/bicepconfig.base.json",
              "experimentalFeaturesEnabled": { "artifactAliasesAndRedirects": true }
            }
            """,
            ("/shared/bicepconfig.base.json", """{ "artifacts": { "redirects": { "oci:contoso.azurecr.io/{name}:{tag}": "./modules/{name}.bicep" } } }"""),
            ("/shared/modules/storage.bicep", ""));

        var resolution = services.GetRequiredService<ArtifactReferenceResolver>().TryResolveModule(CreateUri("/repo/main.bicep"), new("oci:contoso.azurecr.io/storage:1.0.0")).Unwrap();

        resolution.Reference.Should().BeOfType<LocalArtifactReference>().Which.File.Uri.Path.Should().Be("/shared/modules/storage.bicep");
        resolution.Redirect!.DeclaringConfigUri.Path.Should().Be("/shared/bicepconfig.base.json");
    }

    [TestMethod]
    public void TryResolve_MixedCaseTemplateSpec_ExactKeyWinsOverCapture()
    {
        const string exactKey = "ts:00000000-0000-0000-0000-000000000000/specs-rg/vnet:1.0";
        var services = Setup(BicepConfig.Replace("\"redirects\": {", $"\"redirects\": {{ \"{exactKey}\": \"./specs/vnet.json\","));

        var resolution = Resolve(services, ArtifactType.Module, exactKey.Replace("vnet", "VNET")).Unwrap();

        resolution.Redirect!.MatchedKey.Should().Be(exactKey);
    }

    [TestMethod]
    [DataRow("extension localExt", "[]")]
    [DataRow("", """["localExt"]""")]
    public void RedirectedReferences_ConfiguredExtensionInSubdirectory_MatchesOriginalPath(string source, string implicitExtensions)
    {
        var services = Setup($$"""
            {
              "experimentalFeaturesEnabled": { "artifactAliasesAndRedirects": true },
              "extensions": { "localExt": "file:./extensions/local.tgz" },
              "implicitExtensions": {{implicitExtensions}},
              "artifacts": {
                "redirects": { "file:./extensions/local.tgz": "./extensions/foo.tgz" }
              }
            }
            """, ("/repo/sub/main.bicep", source));
        var model = services.GetRequiredService<BicepCompiler>().CreateCompilationWithoutRestore(CreateUri("/repo/sub/main.bicep")).GetEntrypointSemanticModel();

        var redirect = model.RedirectedReferences.Should().ContainSingle().Which.Redirect;
        redirect.SourceText.Should().Be("file:./extensions/local.tgz");
        redirect.TargetUri.Path.Should().Be("/repo/extensions/foo.tgz");
    }

    [TestMethod]
    public void RedirectedReferences_SharedAuxiliaryFile_ReportsOnlyRedirectedCalls()
    {
        var model = Compile("""
            var direct = loadTextContent('./overrides/notice.txt')
            var text = loadTextContent('assets::notice.txt')
            var json = loadJsonContent('assets::notice.txt')
            var yaml = loadYamlContent('assets::notice.txt')
            var encoded = loadFileAsBase64('assets::notice.txt')
            """, additionalFiles: ("/repo/overrides/notice.txt", """{"notice":"hello"}"""));

        model.RedirectedReferences.Select(reference => TextCoordinateConverter.GetPosition(model.SourceFile.LineStarts, reference.Span.Position).line + 1)
            .Should().Equal(2, 3, 4, 5);
    }

    [TestMethod]
    public void RedirectedReferences_TargetDeletedAfterLoad_RetainsAuxiliaryFileRedirect()
    {
        var services = Setup(BicepConfig, ("/repo/main.bicep", "var notice = loadTextContent('assets::notice.txt')"));
        var model = services.GetRequiredService<BicepCompiler>().CreateCompilationWithoutRestore(CreateUri("/repo/main.bicep")).GetEntrypointSemanticModel();
        var value = model.Root.VariableDeclarations.Single().DeclaringVariable.Value;
        model.GetTypeInfo(value).Should().BeOfType<StringLiteralType>().Which.RawStringValue.Should().Be("redirected");

        services.GetRequiredService<IFileExplorer>().GetFile(CreateUri("/repo/overrides/notice.txt")).Delete();

        model.RedirectedReferences.Should().ContainSingle().Which.Redirect.TargetUri.Path.Should().Be("/repo/overrides/notice.txt");
    }

    [TestMethod]
    public void ArtifactRedirectRule_RedirectedModulesExtensionsAndDataFiles_ReportedOnEachReference()
    {
        var model = Compile("""
            extension 'oci:contoso.azurecr.io/extensions/foo:1.0.0'
            module first 'avm::res/storage/storage-account:0.31.0' = { name: 'first' }
            module second 'avm::res/storage/storage-account:0.31.0' = { name: 'second' }
            module viaCanonical 'mar::avm/res/network/virtual-network:0.7.2' = { name: 'viaCanonical' }
            module sameArtifact 'oci:mcr.microsoft.com/bicep/avm/res/network/virtual-network:0.7.2' = { name: 'sameArtifact' }
            module mocked 'br/mocked:network/subnet:1.0.0' = { name: 'mocked' }
            module local './local.bicep' = { name: 'local' }
            var notice = loadTextContent('assets::notice.txt')
            var notRedirected = loadTextContent('file:./assets/notice.txt')
            """);

        // Messages show the reference as written and the key that matched it.
        GetRedirectDiagnostics(model).Should().Equal(
            "[1] \"oci:contoso.azurecr.io/extensions/foo:1.0.0\" was redirected to the local file \"extensions/foo.tgz\" by \"oci:contoso.azurecr.io/extensions/foo:{tag}\" in \"bicepconfig.json\".",
            "[2] \"avm::res/storage/storage-account:0.31.0\" was redirected to the local file \"overrides/storage.bicep\" by \"avm::res/storage/storage-account:{tag}\" in \"bicepconfig.json\".",
            "[3] \"avm::res/storage/storage-account:0.31.0\" was redirected to the local file \"overrides/storage.bicep\" by \"avm::res/storage/storage-account:{tag}\" in \"bicepconfig.json\".",
            "[4] \"mar::avm/res/network/virtual-network:0.7.2\" was redirected to the local file \"avm/res/network/virtual-network/main.bicep\" by \"oci:mcr.microsoft.com/bicep/avm/res/{...path}:{tag}\" in \"bicepconfig.json\".",
            "[5] \"oci:mcr.microsoft.com/bicep/avm/res/network/virtual-network:0.7.2\" was redirected to the local file \"avm/res/network/virtual-network/main.bicep\" by \"oci:mcr.microsoft.com/bicep/avm/res/{...path}:{tag}\" in \"bicepconfig.json\".",
            "[8] \"assets::notice.txt\" was redirected to the local file \"overrides/notice.txt\" by \"assets::notice.txt\" in \"bicepconfig.json\".");
        model.GetAllDiagnostics().Where(x => x.Code == ArtifactRedirectRule.Code).Should().OnlyContain(x => x.Level == DiagnosticLevel.Warning);

        // The data file was loaded from the redirect target.
        var notice = model.Root.VariableDeclarations.Single(x => x.Name == "notice");
        model.GetTypeInfo(notice.DeclaringVariable.Value).Should().BeOfType<StringLiteralType>().Which.RawStringValue.Should().Be("redirected");
    }

    [TestMethod]
    public void ArtifactRedirectRule_LevelError_BlocksCompilation()
    {
        var model = Compile(
            "module storage 'avm::res/storage/storage-account:0.31.0' = { name: 'storage' }",
            BicepConfig.Replace("\"artifacts\": {", "\"analyzers\": { \"core\": { \"rules\": { \"artifact-redirect\": { \"level\": \"error\" } } } }, \"artifacts\": {"));

        model.GetAllDiagnostics().Should().ContainSingle(x => x.Code == ArtifactRedirectRule.Code).Which.Level.Should().Be(DiagnosticLevel.Error);
        model.HasErrors().Should().BeTrue();
    }

    [TestMethod]
    public void ArtifactRedirectRule_DisableNextLine_SuppressesOnlyThatReference()
    {
        var model = Compile("""
            #disable-next-line artifact-redirect
            module first 'avm::res/storage/storage-account:0.31.0' = { name: 'first' }
            module second 'avm::res/storage/storage-account:0.31.0' = { name: 'second' }
            """);

        GetRedirectDiagnostics(model).Should().ContainSingle().Which.Should().StartWith("[3] ");
    }

    [TestMethod]
    public void LoadDirectoryFileInfo_ArgumentMatchesRedirect_ReportsErrorInsteadOfIgnoringIt()
    {
        var model = Compile(
            """
            var redirected = loadDirectoryFileInfo('assets::policies')
            var notRedirected = loadDirectoryFileInfo('assets::')
            """,
            BicepConfig.Replace("\"assets::notice.txt\":", "\"assets::policies\": \"./overrides/notice.txt\",\n      \"assets::notice.txt\":"));

        // Only the argument that matches a key is reported.
        model.GetAllDiagnostics().Where(x => x.Code == "BCP473").Select(x => $"{x.Code}: {x.Message}").Should().Equal(
            "BCP473: The reference \"assets::policies\" matches an entry in \"artifacts.redirects\", but a redirect can't apply to a directory, because a redirect target must be a file. Remove the entry, or use a file alias to point the reference elsewhere.");
    }

    [TestMethod]
    [DataRow("oci:contoso.azurecr.io/notice.txt:1.0")]
    [DataRow("br:contoso.azurecr.io/notice.txt:1.0")]
    [DataRow("br/public:notice.txt:1.0")]
    [DataRow("ts/specs:notice:1.0")]
    [DataRow("company::notice.txt")]
    [DataRow("avm::notice.txt")]
    public void TryResolve_AuxiliaryFileWithRegistryReference_ReportsErrorEvenWhenRedirectMatches(string referenceText)
    {
        var services = Setup(BicepConfig.Replace("\"assets::notice.txt\":", $"\"{referenceText}\": \"./overrides/notice.txt\",\n      \"assets::notice.txt\":"));
        var resolver = services.GetRequiredService<ArtifactReferenceResolver>();

        resolver.TryResolveAuxiliaryFile(CreateUri("/repo/main.bicep"), referenceText).IsSuccess(out _, out var errorBuilder).Should().BeFalse();
        errorBuilder!(DiagnosticBuilder.ForDocumentStart()).Code.Should().Be("BCP466");
    }

    [TestMethod]
    [DataRow("assets::missing.txt")]
    [DataRow("file:missing.txt")]
    public void TryResolveAuxiliaryFile_LocalReferenceToMissingFileMatchingRedirect_ReturnsTarget(string referenceText)
    {
        var services = Setup(BicepConfig.Replace("\"assets::notice.txt\":", $"\"{referenceText}\": \"./overrides/notice.txt\",\n      \"assets::notice.txt\":"));

        var resolution = services.GetRequiredService<ArtifactReferenceResolver>().TryResolveAuxiliaryFile(CreateUri("/repo/main.bicep"), referenceText).Unwrap();

        resolution.Reference.File.Uri.Path.Should().Be("/repo/overrides/notice.txt");
        resolution.Redirect!.MatchedKey.Should().Be(referenceText);
    }

    [TestMethod]
    public void LoadFunctions_RegistryReferenceMatchingRedirect_ReportsRegistryReferenceError()
    {
        var model = Compile(
            """
            var file = loadTextContent('company::notice.txt')
            var directory = loadDirectoryFileInfo('company::policies')
            """,
            BicepConfig.Replace("\"assets::notice.txt\":", "\"company::notice.txt\": \"./overrides/notice.txt\",\n      \"company::policies\": \"./overrides/notice.txt\",\n      \"assets::notice.txt\":"));

        model.GetAllDiagnostics().Where(x => x.Code is "BCP466" or "BCP473" || x.Code == ArtifactRedirectRule.Code).Select(x => x.Code).Should().Equal("BCP466", "BCP466");
    }

    [TestMethod]
    public void SourceFileGroupingBuilder_RedirectedModuleInCycle_KeepsRedirectOnFailedDependency()
    {
        var model = Compile(
            "module cyclic 'company::cyclic:1.0.0' = { name: 'cyclic' }",
            additionalFiles: ("/repo/company/cyclic/1.0.0.bicep", "module back '../../main.bicep' = { name: 'back' }"));

        var syntax = model.SourceFile.ProgramSyntax.Declarations.OfType<ModuleDeclarationSyntax>().Single();
        var dependency = model.SourceFileGrouping.ArtifactLookup[syntax].Should().BeOfType<ArtifactDependency.Failed>().Subject;
        dependency.Redirect!.MatchedKey.Should().Be("company::{name}:{tag}");
        GetRedirectDiagnostics(model).Should().ContainSingle();
    }

    private static IServiceProvider Setup(string bicepConfig = BicepConfig, params (string Path, string Contents)[] additionalFiles)
    {
        var fileExplorer = new InMemoryFileExplorer();
        fileExplorer.GetFile(CreateUri("/repo/bicepconfig.json")).WriteAllText(bicepConfig);
        foreach (var path in ExistingFiles)
        {
            fileExplorer.GetFile(CreateUri(path)).WriteAllText(path.EndsWith(".txt", StringComparison.Ordinal) ? "redirected" : "");
        }

        fileExplorer.GetDirectory(CreateUri("/repo/overrides/")).EnsureExists();
        foreach (var (path, contents) in additionalFiles)
        {
            fileExplorer.GetFile(CreateUri(path)).WriteAllText(contents);
        }

        return new ServiceCollection()
            .AddSingleton<IFileExplorer>(fileExplorer)
            .AddBicepCore()
            .BuildServiceProvider();
    }

    private static SemanticModel Compile(string mainContents, string bicepConfig = BicepConfig, params (string Path, string Contents)[] additionalFiles)
    {
        var services = Setup(bicepConfig, [("/repo/main.bicep", mainContents), .. additionalFiles]);

        return services.GetRequiredService<BicepCompiler>().CreateCompilationWithoutRestore(CreateUri("/repo/main.bicep")).GetEntrypointSemanticModel();
    }

    private static IEnumerable<string> GetRedirectDiagnostics(SemanticModel model) => model.GetAllDiagnostics()
        .Where(x => x.Code == ArtifactRedirectRule.Code)
        .Select(x => $"[{TextCoordinateConverter.GetPosition(model.SourceFile.LineStarts, x.Span.Position).line + 1}] {x.Message}");

    private static ResultWithDiagnosticBuilder<ArtifactResolution<ArtifactReference>> Resolve(IServiceProvider services, ArtifactType artifactType, string referenceText) =>
        artifactType == ArtifactType.Extension
            ? services.GetRequiredService<ArtifactReferenceResolver>().TryResolveExtension(CreateUri("/repo/main.bicep"), new(referenceText))
            : services.GetRequiredService<ArtifactReferenceResolver>().TryResolveModule(CreateUri("/repo/main.bicep"), new(referenceText));

    // Paths are formatted as native file paths, which differ between Windows and Linux.
    private static string Describe(IDiagnostic diagnostic) => $"{diagnostic.Code}: {diagnostic.Message
        .Replace(CreateUri("/repo/bicepconfig.json").ToString(), "<bicepconfig>")
        .Replace(CreateUri("/repo/missing/storage.bicep").ToString(), "<repo>/missing/storage.bicep")
        .Replace(CreateUri("/repo/overrides/").ToString(), "<repo>/overrides/")}";

    private static string Describe(ResultWithDiagnosticBuilder<ArtifactResolution<ArtifactReference>> result)
    {
        if (!result.IsSuccess(out var resolution, out var errorBuilder))
        {
            return Describe(errorBuilder(DiagnosticBuilder.ForDocumentStart()));
        }

        var description = $"{resolution.Reference.GetType().Name} {resolution.Reference.FullyQualifiedReference}";
        if (resolution.Reference is LocalArtifactReference local)
        {
            description += $" -> {local.File.Uri.Path}";
        }

        if (resolution.Redirect is { } redirect)
        {
            description += $" [{redirect.MatchedKey}]";
        }

        return description;
    }
}
