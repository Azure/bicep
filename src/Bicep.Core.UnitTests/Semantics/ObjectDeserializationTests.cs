// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Parsing;
using Bicep.Core.Semantics;
using Bicep.Core.Syntax;
using Bicep.Core.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace Bicep.Core.UnitTests.Semantics
{

    [TestClass]
    public class ObjectDeserializationTests
    {

        private const string SIMPLE_JSON = """
            {
              "string": "someVal",
              "string1": "10",
              "int": 123,
              "array": [
                1,
                2
              ],
              "object": {
                "nestedString": "someVal",
                "nestedObject": {
                  "nestedInt": 1
                },
                "nestedArray": [
                  1,
                  2
                ]
              }
            }
            """;

        private const string COMPLEX_JSON = """
            {
              "label": "dateTimeFromEpoch",
              "kind": "function",
              "value": "```bicep\ndateTimeFromEpoch([epochTime: int]): string\n\n```\nConverts an epoch time integer value to an [ISO 8601](https://en.wikipedia.org/wiki/ISO_8601) dateTime string.\n",
              "documentation": {
                "kind": "markdown",
                "value": "```bicep\ndateTimeFromEpoch([epochTime: int]): string\n\n```\nConverts an epoch time integer value to an [ISO 8601](https://en.wikipedia.org/wiki/ISO_8601) dateTime string.\n"
              },
              "deprecated": false,
              "preselect": false,
              "sortText": "3_dateTimeFromEpoch",
              "insertTextFormat": "snippet",
              "insertTextMode": "adjustIndentation",
              "textEdit": {
                "range": {},
                "newText": "dateTimeFromEpoch($0)"
                },
              "command": {
                "title": "signature help",
                "command": "editor.action.triggerParameterHints"
              }
            }
            """;

        [TestMethod]
        public void Commented_YAML_file_content_gets_deserialized_into_JSON()
        {
            var yml = @"
                string: someVal
                int: 123
                array:
                - 1
                #comment
                - 2
                #comment
                object: #more comments
                    nestedString: someVal
                    nestedObject:
                        nestedInt: 1
                    nestedArray:
                    - 1
                    - 2";

            CompareSimpleJSON(yml);
        }

        [TestMethod]
        public void JSON_file_content_gets_deserialized_into_JSON()
        {
            var json = SIMPLE_JSON;
            CompareSimpleJSON(json);
        }


        private static void CompareSimpleJSON(string json)
        {
            var arguments = new FunctionArgumentSyntax[4];
            new YamlObjectParser().TryExtractFromObject(json, null, [arguments[0]]).IsSuccess(out var jToken);
            var correctList = new List<int> { 1, 2 };
            var correctObject = new Dictionary<string, int> { { "nestedInt", 1 }, };

            Assert.AreEqual("someVal", (string?)jToken!["string"]);
            Assert.AreEqual(123, (int)jToken["int"]!);

            CollectionAssert.AreEqual(correctList, jToken["array"]?.ToObject<List<int>>());
            Assert.AreEqual(1, (int)jToken["array"]![0]!);
            Assert.AreEqual(2, (int)jToken["array"]![1]!);

            CollectionAssert.AreEqual(correctObject, jToken["object"]?["nestedObject"]?.ToObject<Dictionary<string, int>>());
            Assert.AreEqual("someVal", (string?)jToken["object"]?["nestedString"]);

            Assert.AreEqual(1, (int)jToken["object"]?["nestedObject"]?["nestedInt"]!);
            Assert.AreEqual(1, (int)jToken["object"]?["nestedArray"]![0]!);
            Assert.AreEqual(2, (int)jToken["object"]?["nestedArray"]![1]!);
        }

        [TestMethod]
        public void Unparsable_YAML()
        {
            var invalidYml = @"
                string: someVal
                int: 123
                array:
                - 1
                // comment
                - 2
                object:
                    nestedString: someVal
                    nestedObject:
                        nestedInt: 1
                    nestedArray:
                    - 1
                    - 2";

            var span = new TextSpan(0, 10 - 0);
            new YamlObjectParser().TryExtractFromObject(invalidYml, null, [span]).IsSuccess(out _, out var errorDiagnostic);
            Assert.AreEqual("BCP340", errorDiagnostic!.Code);
        }

        [TestMethod]
        public void Multi_document_YAML_returns_dedicated_diagnostic()
        {
            var multiDocYml = "abc: 'def'\n---\nghi: 'jkl'\n";

            var span = new TextSpan(0, 10);
            new YamlObjectParser().TryExtractFromObject(multiDocYml, null, [span]).IsSuccess(out _, out var errorDiagnostic);
            Assert.AreEqual("BCP467", errorDiagnostic!.Code);
        }

        [TestMethod]
        public void Single_document_YAML_with_leading_separator_still_parses()
        {
            var span = new TextSpan(0, 10);
            Assert.IsTrue(new YamlObjectParser().TryExtractFromObject("---\nabc: 'def'\n", null, [span]).IsSuccess(out var jToken));
            Assert.AreEqual("def", (string?)jToken["abc"]);
        }

        [TestMethod]
        public void Unparsable_JSON()
        {
            var invalidJson = @"
                string: someVal
                int: 123
                array:
                - 1
                // comment
                - 2
                object:
                    nestedString: someVal
                    nestedObject:
                        nestedInt: 1
                    nestedArray:
                    - 1
                    - 2";

            var span = new TextSpan(0, 10 - 0);
            new JsonObjectParser().TryExtractFromObject(invalidJson, null, [span]).IsSuccess(out _, out var errorDiagnostic);
            Assert.AreEqual("BCP186", errorDiagnostic!.Code);
        }

        [TestMethod]
        public void Complex_JSON_gets_deserialized_into_JSON()
        {
            var json = COMPLEX_JSON;
            var arguments = new FunctionArgumentSyntax[4];
            new YamlObjectParser().TryExtractFromObject(json, null, [arguments[0]]).IsSuccess(out var jToken);
            var expectedValue = "```bicep\ndateTimeFromEpoch([epochTime: int]): string\n\n```\nConverts an epoch time integer value to an [ISO 8601](https://en.wikipedia.org/wiki/ISO_8601) dateTime string.\n";
            Assert.AreEqual(expectedValue, (string?)jToken!["documentation"]!["value"]);
        }


        [TestMethod]
        public void Simple_YAML_file_content_gets_deserialized_into_JSON()
        {
            var yml = @"
                 name: George Washington
                 age: 89
                 height_in_inches: 5.75
                 addresses:
                   home:
                     street:
                        house_number: '400'
                        street_name: Mockingbird Lane
                     city: Louaryland
                     state: Hawidaho
                     zip: 99970";

            var arguments = new FunctionArgumentSyntax[4];
            new YamlObjectParser().TryExtractFromObject(yml, null, [arguments[0]]).IsSuccess(out var jToken);

            Assert.AreEqual("George Washington", (string?)jToken!["name"]);
            Assert.AreEqual("400", (string?)jToken["addresses"]!["home"]!["street"]!["house_number"]);
            Assert.AreEqual(89, (int)jToken["age"]!);
            Assert.AreEqual("Louaryland", (string?)jToken["addresses"]!["home"]!["city"]);
        }

        [TestMethod]
        public void YAML_scalar_alias_gets_deserialized_into_JSON()
        {
            var yml = """
                source: &CIDR 10.0.0.0/17
                alias: *CIDR
                """;

            var span = new TextSpan(0, 0);
            Assert.IsTrue(new YamlObjectParser().TryExtractFromObject(yml, null, [span]).IsSuccess(out var jToken));

            Assert.AreEqual("10.0.0.0/17", (string?)jToken!["source"]);
            Assert.AreEqual("10.0.0.0/17", (string?)jToken["alias"]);
        }

        [TestMethod]
        public void YAML_nested_aliases_copy_mapping_and_scalar_values()
        {
            var yaml = """
                name: &name example
                group: &group { name: *name }
                copies: [*group, *group]
                """;

            var result = new YamlObjectParser().TryExtractFromObject(yaml, null, [new TextSpan(0, 0)]);
            Assert.IsTrue(result.IsSuccess(out var token));
            Assert.IsTrue(JToken.DeepEquals(JArray.Parse("""[{"name":"example"},{"name":"example"}]"""), token["copies"]));
        }

        [TestMethod]
        [DataRow("missing: *unknown")]
        [DataRow("recursive: &group [*group]")]
        public void YAML_invalid_aliases_return_parse_diagnostic(string yaml)
        {
            var result = new YamlObjectParser().TryExtractFromObject(yaml, null, [new TextSpan(0, 0)]);
            Assert.IsFalse(result.IsSuccess(out _, out var diagnostic));
            Assert.AreEqual("BCP340", diagnostic!.Code);
        }

        [TestMethod]
        [DataRow(31, true)]
        [DataRow(32, false)]
        public void YAML_collection_alias_respects_expanded_depth(int enclosingDepth, bool expectedSuccess)
        {
            var source = new string('[', 32) + "value" + new string(']', 32);
            var copy = new string('[', enclosingDepth) + "*source" + new string(']', enclosingDepth);
            var yaml = $"source: &source {source}\ncopy: {copy}";

            var result = new YamlObjectParser().TryExtractFromObject(yaml, null, [new TextSpan(0, 0)]);

            Assert.AreEqual(expectedSuccess, result.IsSuccess(out var token, out var diagnostic));
            if (expectedSuccess)
            {
                var copiedSource = token!["copy"]!;
                for (var i = 0; i < enclosingDepth; i++)
                {
                    copiedSource = copiedSource[0]!;
                }

                Assert.IsTrue(JToken.DeepEquals(token["source"], copiedSource));
            }
            else
            {
                Assert.AreEqual("BCP340", diagnostic!.Code);
            }
        }

        [TestMethod]
        [DataRow(512 * 1024, true)]
        [DataRow(512 * 1024 + 1, false)]
        public void YAML_scalar_aliases_share_an_expansion_budget(int scalarLength, bool expectedSuccess)
        {
            var value = new string('x', scalarLength);
            var yaml = $"source: &a {value}\ncopies: [*a, *a]";
            var result = new YamlObjectParser().TryExtractFromObject(yaml, null, [new TextSpan(0, 0)]);

            Assert.AreEqual(expectedSuccess, result.IsSuccess(out var token, out var diagnostic));
            if (expectedSuccess)
            {
                Assert.AreEqual(value, (string?)token!["copies"]![1]);
            }
            else
            {
                Assert.AreEqual("BCP474", diagnostic!.Code);
            }
        }
    }

}
