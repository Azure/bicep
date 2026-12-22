// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.UnitTests.Utils;
using Bicep.LangServer.IntegrationTests.Assertions;
using Bicep.LangServer.IntegrationTests.Helpers;
using Bicep.LanguageServer.Extensions;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Bicep.LangServer.IntegrationTests;

public partial class CodeActionTests : CodeActionTestBase
{
    [TestMethod]
    [DataRow(
        "output out string = |storageAccountName",
        "Create parameter 'storageAccountName'",
        """
        param storageAccountName string

        output out string = storageAccountName
        """,
        DisplayName = "String output -> param")]
    [DataRow(
        "output out string = |storageAccountName",
        "Create variable 'storageAccountName'",
        """
        var storageAccountName = ''

        output out string = storageAccountName
        """,
        DisplayName = "String output -> var")]
    [DataRow(
        "output total int = |replicas + 2",
        "Create parameter 'replicas'",
        """
        param replicas int

        output total int = replicas + 2
        """,
        DisplayName = "Arithmetic -> int param")]
    [DataRow(
        "output total int = |replicas + 2",
        "Create variable 'replicas'",
        """
        var replicas = 0

        output total int = replicas + 2
        """,
        DisplayName = "Arithmetic -> int var")]
    [DataRow(
        "output isDisabled bool = !|isEnabled",
        "Create parameter 'isEnabled'",
        """
        param isEnabled bool

        output isDisabled bool = !isEnabled
        """,
        DisplayName = "Logical not -> bool param")]
    [DataRow(
        "output result string = (|isEnabled) ? 'yes' : 'no'",
        "Create parameter 'isEnabled'",
        """
        param isEnabled bool

        output result string = (isEnabled) ? 'yes' : 'no'
        """,
        DisplayName = "Parenthesized ternary condition -> bool param")]
    [DataRow(
        """
        resource pe 'Microsoft.Network/privateEndpoints@2025-01-01' = if (|enablePe) {
          name: 'pe'
          location: 'westus'
        }
        """,
        "Create parameter 'enablePe'",
        """
        param enablePe bool

        resource pe 'Microsoft.Network/privateEndpoints@2025-01-01' = if (enablePe) {
          name: 'pe'
          location: 'westus'
        }
        """,
        DisplayName = "Resource if condition -> bool param")]
    [DataRow(
        "output isMatch bool = 'test' == |myValue",
        "Create parameter 'myValue'",
        """
        param myValue string

        output isMatch bool = 'test' == myValue
        """,
        DisplayName = "Equality with string literal -> string param")]
    [DataRow(
        "output isGreater bool = |myNumber > 10",
        "Create parameter 'myNumber'",
        """
        param myNumber int

        output isGreater bool = myNumber > 10
        """,
        DisplayName = "Comparison with int literal -> int param")]
    [DataRow(
        "output greeting string = 'Hello, ${|userName}!'",
        "Create parameter 'userName'",
        """
        param userName string

        output greeting string = 'Hello, ${userName}!'
        """,
        DisplayName = "String interpolation -> string param")]
    [DataRow(
        "output items string[] = |myStrings",
        "Create parameter 'myStrings'",
        """
        param myStrings string[]

        output items string[] = myStrings
        """,
        DisplayName = "Typed array -> string[] param")]
    [DataRow(
        "output out array = [for item in |myItems: item]",
        "Create parameter 'myItems'",
        """
        param myItems array

        output out array = [for item in myItems: item]
        """,
        DisplayName = "For-loop iterable -> array param")]
    [DataRow(
        """
        type myType = {
          name: string
          numbers: int
        }

        output myOutput myType? = |myParam
        """,
        "Create parameter 'myParam'",
        """
        type myType = {
          name: string
          numbers: int
        }

        param myParam myType?

        output myOutput myType? = myParam
        """,
        DisplayName = "Nullable user-defined type -> preserves alias and nullability")]
    [DataRow(
        """
        type ConfigType = {
          enabled: bool
          count: int
          name: string
        }

        output out ConfigType = |config
        """,
        "Create variable 'config'",
        """
        type ConfigType = {
          enabled: bool
          count: int
          name: string
        }

        var config = {
          name: ''
          count: 0
          enabled: false
        }

        output out ConfigType = config
        """,
        DisplayName = "User-defined object type -> var with required properties")]
    [DataRow(
        """
        type myType = {
          name: string
          numbers: int
        }

        output myOutput myType = {
          name: |missingName
          numbers: 1
        }
        """,
        "Create parameter 'missingName'",
        """
        type myType = {
          name: string
          numbers: int
        }

        param missingName string

        output myOutput myType = {
          name: missingName
          numbers: 1
        }
        """,
        DisplayName = "Property inside UDT object -> infers property type, not outer UDT")]
    [DataRow(
        """
        param storageAccountName string
        param location string

        resource st 'Microsoft.Storage/storageAccounts@2023-01-01' = {
          name: storageAccountName
          location: location
          sku: |storagesku
        }
        """,
        "Create parameter 'storagesku'",
        """
        param storageAccountName string
        param location string
        param storagesku resourceInput<'Microsoft.Storage/storageAccounts@2023-01-01'>.sku

        resource st 'Microsoft.Storage/storageAccounts@2023-01-01' = {
          name: storageAccountName
          location: location
          sku: storagesku
        }
        """,
        DisplayName = "Resource complex property -> resourceInput param inserted after existing params")]
    [DataRow(
        """
        resource st 'Microsoft.Storage/storageAccounts@2023-01-01' = {
          name: 'st'
          location: 'westus'
          sku: { name: 'Standard_LRS' }
          kind: 'StorageV2'
          properties: {
            encryption: |enc
          }
        }
        """,
        "Create parameter 'enc'",
        """
        param enc resourceInput<'Microsoft.Storage/storageAccounts@2023-01-01'>.properties.encryption

        resource st 'Microsoft.Storage/storageAccounts@2023-01-01' = {
          name: 'st'
          location: 'westus'
          sku: { name: 'Standard_LRS' }
          kind: 'StorageV2'
          properties: {
            encryption: enc
          }
        }
        """,
        DisplayName = "Nested resource object property -> resourceInput param")]
    [DataRow(
        """
        resource st 'Microsoft.Storage/storageAccounts@2023-01-01' = {
          name: 'st'
          location: 'westus'
          sku: { name: 'Standard_LRS' }
          kind: 'StorageV2'
          properties: {
            accessTier: |tier
          }
        }
        """,
        "Create parameter 'tier'",
        """
        param tier resourceInput<'Microsoft.Storage/storageAccounts@2023-01-01'>.properties.accessTier

        resource st 'Microsoft.Storage/storageAccounts@2023-01-01' = {
          name: 'st'
          location: 'westus'
          sku: { name: 'Standard_LRS' }
          kind: 'StorageV2'
          properties: {
            accessTier: tier
          }
        }
        """,
        DisplayName = "Resource union enum property -> resourceInput param")]
    [DataRow(
        """
        resource st 'Microsoft.Storage/storageAccounts@2023-01-01' = {
          name: |storageAccountName
          location: 'westus'
          sku: { name: 'Standard_LRS' }
          kind: 'StorageV2'
          tags: {
            env: 'prod'
          }
        }
        """,
        "Create parameter 'storageAccountName'",
        """
        param storageAccountName string

        resource st 'Microsoft.Storage/storageAccounts@2023-01-01' = {
          name: storageAccountName
          location: 'westus'
          sku: { name: 'Standard_LRS' }
          kind: 'StorageV2'
          tags: {
            env: 'prod'
          }
        }
        """,
        DisplayName = "Resource primitive name property -> string param")]
    [DataRow(
        """
        resource st 'Microsoft.Storage/storageAccounts@2023-01-01' = {
          name: 'st'
          location: 'westus'
          sku: { name: 'Standard_LRS' }
          kind: 'StorageV2'
          tags: {
            env: |envTag
          }
        }
        """,
        "Create parameter 'envTag'",
        """
        param envTag string

        resource st 'Microsoft.Storage/storageAccounts@2023-01-01' = {
          name: 'st'
          location: 'westus'
          sku: { name: 'Standard_LRS' }
          kind: 'StorageV2'
          tags: {
            env: envTag
          }
        }
        """,
        DisplayName = "Resource tags additionalProperty -> string param, not invalid resourceInput")]
    [DataRow(
        """
        resource st 'Microsoft.Storage/storageAccounts@2023-01-01' = {
          name: 'st${|suffix}'
          location: 'westus'
          sku: { name: 'Standard_LRS' }
          kind: 'StorageV2'
        }
        """,
        "Create parameter 'suffix'",
        """
        param suffix string

        resource st 'Microsoft.Storage/storageAccounts@2023-01-01' = {
          name: 'st${suffix}'
          location: 'westus'
          sku: { name: 'Standard_LRS' }
          kind: 'StorageV2'
        }
        """,
        DisplayName = "String interpolation in resource property -> string param")]
    [DataRow(
        """
        param storageName1 string

        output out string = |storageName2
        """,
        "Create parameter 'storageName2'",
        """
        param storageName1 string

        param storageName2 string

        output out string = storageName2
        """,
        DisplayName = "BCP082 similar name -> also offers create param")]
    [DataRow(
        """
        type Port = int

        output p Port = |myPort
        """,
        "Create parameter 'myPort'",
        """
        type Port = int

        param myPort Port

        output p Port = myPort
        """,
        DisplayName = "UDT alias of int -> preserves alias")]
    [DataRow(
        """
        type Inner = {
          x: int
        }

        output o Inner? = |myInner
        """,
        "Create parameter 'myInner'",
        """
        type Inner = {
          x: int
        }

        param myInner Inner?

        output o Inner? = myInner
        """,
        DisplayName = "Nullable UDT -> preserves alias and nullability")]
    [DataRow(
        """
        resource st 'Microsoft.Storage/storageAccounts@2023-01-01' = {
          name: 'st'
          location: 'westus'
          sku: { name: 'Standard_LRS' }
          kind: 'StorageV2'

          resource blobServices 'blobServices' = {
            name: 'default'
            properties: {
              cors: |corsRules
            }
          }
        }
        """,
        "Create parameter 'corsRules'",
        """
        param corsRules resourceInput<'Microsoft.Storage/storageAccounts/blobServices@2023-01-01'>.properties.cors

        resource st 'Microsoft.Storage/storageAccounts@2023-01-01' = {
          name: 'st'
          location: 'westus'
          sku: { name: 'Standard_LRS' }
          kind: 'StorageV2'

          resource blobServices 'blobServices' = {
            name: 'default'
            properties: {
              cors: corsRules
            }
          }
        }
        """,
        DisplayName = "Nested child resource property -> full qualified resourceInput type")]
    [DataRow(
        "output items string[] = |missingItems",
        "Create variable 'missingItems'",
        """
        var missingItems = []

        output items string[] = missingItems
        """,
        DisplayName = "Array output -> empty array var initializer")]
    [DataRow(
        """
        @discriminator('kind')
        type Shape = { kind: 'circle', radius: int } || { kind: 'square', side: int }

        output s Shape = |myShape
        """,
        "Create variable 'myShape'",
        """
        @discriminator('kind')
        type Shape = { kind: 'circle', radius: int } | { kind: 'square', side: int }

        var myShape = {
          kind: 'circle'
          radius: 0
        }

        output s Shape = myShape
        """,
        DisplayName = "Discriminated object type -> var initializer with discriminator and required properties")]
    [DataRow(
        "output tier ('Hot' || 'Cool') = |myTier",
        "Create variable 'myTier'",
        """
        var myTier = 'Cool'

        output tier ('Hot' | 'Cool') = myTier
        """,
        DisplayName = "String literal union -> var initializer picks first literal")]
    [DataRow(
        "var x = |missingVal",
        "Create parameter 'missingVal'",
        """
        param missingVal object? /* unknown */

        var x = missingVal
        """,
        DisplayName = "Unknown context -> fallback object? param")]
    [DataRow(
        "var x = |missingVal",
        "Create variable 'missingVal'",
        """
        var missingVal = ''

        var x = missingVal
        """,
        DisplayName = "Unknown context -> fallback empty string var")]
    [DataRow(
        "output ok bool = true && |isReady",
        "Create parameter 'isReady'",
        """
        param isReady bool

        output ok bool = true && isReady
        """,
        DisplayName = "Logical and -> bool param")]
    [DataRow(
        "output neg int = -|offset",
        "Create parameter 'offset'",
        """
        param offset int

        output neg int = -offset
        """,
        DisplayName = "Unary minus -> int param")]
    [DataRow(
        "output items int[] = [|missingItem]",
        "Create parameter 'missingItem'",
        """
        param missingItem int

        output items int[] = [missingItem]
        """,
        DisplayName = "Array item -> element type param")]
    [DataRow(
        """
        type MyType = {
          name: string
        }

        param p MyType = |defaultVal
        """,
        "Create parameter 'defaultVal'",
        """
        type MyType = {
          name: string
        }

        param defaultVal MyType

        param p MyType = defaultVal
        """,
        DisplayName = "Parameter default value with UDT -> preserves UDT alias")]
    [DataRow(
        """
        type MyType = {
          name: string
        }

        var v MyType = |defaultVal
        """,
        "Create parameter 'defaultVal'",
        """
        type MyType = {
          name: string
        }

        param defaultVal MyType

        var v MyType = defaultVal
        """,
        DisplayName = "Typed variable declaration with UDT -> preserves UDT alias")]
    [DataRow(
        """
        var existingVar = 'a'
        output out string = |missingVar
        """,
        "Create variable 'missingVar'",
        """
        var existingVar = 'a'
        var missingVar = ''
        output out string = missingVar
        """,
        DisplayName = "Existing var above -> inserts new var immediately after")]
    [DataRow(
        "output cmp bool = 'a' < |other",
        "Create parameter 'other'",
        """
        param other string

        output cmp bool = 'a' < other
        """,
        DisplayName = "String comparison (<) -> string param")]
    [DataRow(
        "output cmp bool = |other >= 10",
        "Create parameter 'other'",
        """
        param other int

        output cmp bool = other >= 10
        """,
        DisplayName = "Integer comparison (>=) -> int param")]
    [DataRow(
        """
        type Config = {
          @secure()
          apiKey: string
        }

        var cfg Config = {
          apiKey: |myKey
        }
        """,
        "Create parameter 'myKey'",
        """
        type Config = {
          @secure()
          apiKey: string
        }

        @secure()
        param myKey string

        var cfg Config = {
          apiKey: myKey
        }
        """,
        DisplayName = "Secure object property -> @secure() param")]
    [DataRow(
        """
        @secure()
        type SecretString = string

        var s SecretString = |mySecret
        """,
        "Create parameter 'mySecret'",
        """
        @secure()
        type SecretString = string

        param mySecret SecretString

        var s SecretString = mySecret
        """,
        DisplayName = "Secure type alias -> preserves alias without duplicate @secure()")]
    public async Task UndefinedSymbolQuickFixShouldGenerateExpectedDeclaration(string inputWithCursor, string expectedTitle, string expectedOutput)
    {
        var server = await ServerWithNamespaceProvider.GetAsync();
        var (actions, file) = await GetCodeActionsForSyntaxTest(inputWithCursor, server: server);
        var action = actions.Should().ContainSingle(a => a.Title == expectedTitle).Subject;

        LspRefactoringHelper.ApplyCodeAction(file, action).Should().HaveSourceText(expectedOutput);
    }

    [TestMethod]
    public async Task UndefinedSymbolInsideFunctionCallsShouldNotMisInferOuterContextType()
    {
        var server = await ServerWithBuiltInTypes.GetAsync();

        var (condActions, condFile) = await GetCodeActionsForSyntaxTest("""
            resource pe 'Microsoft.Network/privateEndpoints@2025-01-01' = if (length(|missingList) > 0) {
              name: 'pe'
              location: 'westus'
            }
            """, server: server);
        var condResult = LspRefactoringHelper.ApplyCodeAction(condFile, condActions.Single(a => a.Title == "Create parameter 'missingList'")).Text;
        condResult.Should().NotContain("param missingList int").And.NotContain("param missingList bool");

        var (loopActions, loopFile) = await GetCodeActionsForSyntaxTest("""
            output nums array = [for i in range(0, |missingCount): i]
            """, server: server);
        var loopResult = LspRefactoringHelper.ApplyCodeAction(loopFile, loopActions.Single(a => a.Title == "Create parameter 'missingCount'")).Text;
        loopResult.Should().NotContain("param missingCount array");
    }

    [TestMethod]
    public async Task CursorOnUnrelatedLineShouldNotOfferUndefinedSymbolQuickFixes()
    {
        var server = await ServerWithBuiltInTypes.GetAsync();
        var (actions, _) = await GetCodeActionsForSyntaxTest("""
            param existingParam string
            |
            output out string = missingName
            """, server: server);

        actions.Select(a => a.Title).Should().NotContain("Create parameter 'missingName'");
        actions.Select(a => a.Title).Should().NotContain("Create variable 'missingName'");
    }

    [TestMethod]
    public async Task RepeatedUndefinedSymbolInSelectionShouldNotDuplicateQuickFixes()
    {
        var server = await ServerWithBuiltInTypes.GetAsync();
        var (actions, _) = await GetCodeActionsForSyntaxTest(
            "output total int = <<replicas + replicas>>",
            server: server);

        actions.Should().ContainSingle(a => a.Title == "Create parameter 'replicas'");
        actions.Should().ContainSingle(a => a.Title == "Create variable 'replicas'");
    }

    [TestMethod]
    [DataRow(
        "param enc resourceInput<'Microsoft.Storage/storageAccounts@2025-06-01'>.properties.encryption",
        """
        module storage 'mod.bicep' = {
          name: 'myModule'
          params: { enc: encryption }
        }
        """,
        "encryption",
        "param encryption resourceInput<'Microsoft.Storage/storageAccounts@2025-06-01'>.properties.encryption",
        DisplayName = "Module resourceInput param -> preserves resourceInput")]
    [DataRow(
        "param enc resourceInput<'Microsoft.Storage/storageAccounts@2025-06-01'>.properties.encryption",
        """
        module storage 'mod.bicep' = if (true) {
          name: 'myModule'
          params: { enc: encryption }
        }
        """,
        "encryption",
        "param encryption resourceInput<'Microsoft.Storage/storageAccounts@2025-06-01'>.properties.encryption",
        DisplayName = "Conditional module resourceInput param -> preserves resourceInput")]
    [DataRow(
        "param enc resourceInput<'Microsoft.Storage/storageAccounts@2025-06-01'>.properties.encryption",
        """
        module storage 'mod.bicep' = [for i in range(0, 2): {
          name: 'myModule-${i}'
          params: { enc: encryption }
        }]
        """,
        "encryption",
        "param encryption resourceInput<'Microsoft.Storage/storageAccounts@2025-06-01'>.properties.encryption",
        DisplayName = "Loop module resourceInput param -> preserves resourceInput")]
    [DataRow(
        """
        type myLocalType = {
          name: string
          count: int
        }
        param cfg myLocalType
        """,
        """
        module storage 'mod.bicep' = {
          name: 'myModule'
          params: { cfg: myCfg }
        }
        """,
        "myCfg",
        "param myCfg {",
        DisplayName = "Module-local UDT -> expands structural type instead of undefined alias")]
    [DataRow(
        """
        param name int
        param cfg {
          name: string
        }
        """,
        """
        module storage 'mod.bicep' = {
          name: 'myModule'
          params: {
            cfg: {
              name: missingName
            }
          }
        }
        """,
        "missingName",
        "param missingName string",
        DisplayName = "Nested object in module params -> infers nested property type")]
    [DataRow(
        """
        @secure()
        param secret string
        """,
        """
        module storage 'mod.bicep' = {
          name: 'myModule'
          params: { secret: mySecret }
        }
        """,
        "mySecret",
        "@secure()\nparam mySecret string",
        DisplayName = "Module @secure() string param -> generates @secure() param")]
    [DataRow(
        """
        @secure()
        param secretObj object
        """,
        """
        module storage 'mod.bicep' = {
          name: 'myModule'
          params: { secretObj: mySecretObj }
        }
        """,
        "mySecretObj",
        "@secure()\nparam mySecretObj object",
        DisplayName = "Module @secure() object param -> generates @secure() param")]
    [DataRow(
        """
        @secure()
        param secret string?
        """,
        """
        module storage 'mod.bicep' = {
          name: 'myModule'
          params: { secret: mySecret }
        }
        """,
        "mySecret",
        "@secure()\nparam mySecret string",
        DisplayName = "Module nullable @secure() string param -> generates @secure() param")]
    public async Task UndefinedSymbolInModuleParamsShouldInferExpectedParameterType(string moduleContents, string mainContents, string missingName, string expectedDeclarationSubstring)
    {
        var (codeActions, file) = await GetCodeActionsForMultiFileUndefinedSymbol(
            "main.bicep",
            mainContents,
            [("mod.bicep", moduleContents)]);

        var action = codeActions.Single(x => x.Title == $"Create parameter '{missingName}'");
        var result = LspRefactoringHelper.ApplyCodeAction(file, action).Text;
        result.Should().Contain(expectedDeclarationSubstring);
    }

    [TestMethod]
    public async Task UndefinedSymbolWithImportedUserDefinedTypeShouldPreserveAlias()
    {
        var typesBicep = """
            @export()
            type SharedConfig = {
              name: string
            }
            """;
        var mainContents = """
            import { SharedConfig } from './types.bicep'

            output cfg SharedConfig = missingCfg
            """;

        var (codeActions, file) = await GetCodeActionsForMultiFileUndefinedSymbol(
            "main.bicep",
            mainContents,
            [("types.bicep", typesBicep)]);

        var action = codeActions.Single(x => x.Title == "Create parameter 'missingCfg'");
        var result = LspRefactoringHelper.ApplyCodeAction(file, action).Text;
        result.Should().Contain("param missingCfg SharedConfig");
    }

    [TestMethod]
    [DataRow("param p string = |defaultVal", "defaultVal", DisplayName = "Direct parameter default value")]
    [DataRow("param p string = '${|defaultVal}'", "defaultVal", DisplayName = "Interpolated expression in parameter default value")]
    public async Task UndefinedSymbolInParameterDefaultValueShouldNotOfferCreateVariable(string inputWithCursor, string missingName)
    {
        var server = await ServerWithNamespaceProvider.GetAsync();
        var (actions, _) = await GetCodeActionsForSyntaxTest(inputWithCursor, server: server);

        var titles = actions.Select(a => a.Title).ToList();
        titles.Should().Contain($"Create parameter '{missingName}'");
        titles.Should().NotContain($"Create variable '{missingName}'");
    }

    [TestMethod]
    public async Task UndefinedSymbolInBicepParamFileShouldOnlyOfferCreateVariable()
    {
        var mainBicep = "param myParam string";
        var paramContents = """
            using './main.bicep'

            param myParam = missingVar
            """;

        var (codeActions, file) = await GetCodeActionsForMultiFileUndefinedSymbol(
            "main.bicepparam",
            paramContents,
            [("main.bicep", mainBicep)]);

        var titles = codeActions.Select(x => x.Title).ToList();
        titles.Should().Contain("Create variable 'missingVar'");
        titles.Should().NotContain("Create parameter 'missingVar'");

        var action = codeActions.Single(x => x.Title == "Create variable 'missingVar'");
        var result = LspRefactoringHelper.ApplyCodeAction(file, action).Text;
        result.Should().Contain("var missingVar = ''");
    }

    private async Task<(IReadOnlyList<CodeAction> actions, LanguageClientFile file)> GetCodeActionsForMultiFileUndefinedSymbol(
        string entryFileName,
        string entryContents,
        params (string fileName, string contents)[] additionalFiles)
    {
        var entryPath = FileHelper.SaveResultFile(TestContext, entryFileName, entryContents);
        var entryDir = Path.GetDirectoryName(entryPath)!;
        var entryDocUri = DocumentUri.FromFileSystemPath(entryPath);
        var entryUri = entryDocUri.ToUriEncoded();

        var files = new Dictionary<Uri, string> { [entryUri] = entryContents };
        foreach (var (fileName, contents) in additionalFiles)
        {
            var path = Path.Combine(entryDir, fileName);
            File.WriteAllText(path, contents);
            files[DocumentUri.FromFileSystemPath(path).ToUriEncoded()] = contents;
        }

        var compilation = Services.BuildCompilation(files, entryUri);
        var bcp057 = compilation.GetEntrypointSemanticModel().GetAllDiagnostics().Single(d => d.Code == "BCP057");
        var helper = await ServerWithBuiltInTypes.GetAsync();
        await helper.OpenFileOnceAsync(TestContext, entryContents, entryDocUri);

        var codeActions = await helper.Client.RequestCodeAction(new CodeActionParams
        {
            TextDocument = new TextDocumentIdentifier(entryDocUri),
            Range = bcp057.ToRange(compilation.SourceFileGrouping.EntryPoint.LineStarts),
        });

        return (codeActions!.Select(x => x.CodeAction!).ToList(), new LanguageClientFile(entryDocUri, entryContents));
    }
}
