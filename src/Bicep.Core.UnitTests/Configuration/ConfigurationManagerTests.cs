// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.IO.Abstractions;
using System.IO.Abstractions.TestingHelpers;
using Bicep.Core.Configuration;
using Bicep.Core.Diagnostics;
using Bicep.Core.UnitTests.Assertions;
using Bicep.Core.UnitTests.Mock;
using Bicep.IO.Abstraction;
using Bicep.IO.FileSystem;
using Bicep.IO.InMemory;
using Bicep.Testing;
using Bicep.Testing.Assertions;
using Bicep.Testing.Extensions;
using Bicep.Testing.IO;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using OnDiskFileSystem = System.IO.Abstractions.FileSystem;

namespace Bicep.Core.UnitTests.Configuration
{
    [TestClass]
    public class ConfigurationManagerTests
    {
        [NotNull]
        public TestContext? TestContext { get; set; }

        [TestMethod]
        public void GetBuiltInConfiguration_NoParameter_ReturnsBuiltInConfigurationWithAnalyzerSettings()
        {
            // Arrange.
            var configuration = BicepConfiguration.BuiltIn;

            // Assert.
            configuration.Should().HaveContents(/*lang=json,strict*/ """
      {
        "cloud": {
          "currentProfile": "AzureCloud",
          "profiles": {
            "AzureBleuCloud": {
              "resourceManagerEndpoint": "https://management.sovcloud-api.fr",
              "activeDirectoryAuthority": "https://login.sovcloud-identity.fr"
            },
            "AzureChinaCloud": {
              "resourceManagerEndpoint": "https://management.chinacloudapi.cn",
              "activeDirectoryAuthority": "https://login.chinacloudapi.cn"
            },
            "AzureCloud": {
              "resourceManagerEndpoint": "https://management.azure.com",
              "activeDirectoryAuthority": "https://login.microsoftonline.com"
            },
            "AzureUSGovernment": {
              "resourceManagerEndpoint": "https://management.usgovcloudapi.net",
              "activeDirectoryAuthority": "https://login.microsoftonline.us"
            }
          },
          "credentialPrecedence": [
            "AzureCLI",
            "AzurePowerShell"
          ]
        },
        "moduleAliases": {
          "ts": {},
          "br": {
            "public": {
              "registry": "mcr.microsoft.com",
              "modulePath": "bicep"
            }
          }
        },
        "moduleAliasesMock": {
         "br": {}
        },
        "extensions": {
          "az": "builtin:",
          "kubernetes": "builtin:"
        },
        "implicitExtensions": ["az"],
        "analyzers": {
          "core": {
            "verbose": false,
            "enabled": true,
            "rules": {
              "no-hardcoded-env-urls": {
                "level": "warning",
                "disallowedhosts": [
                  "azuredatalakeanalytics.net",
                  "azuredatalakestore.net",
                  "batch.core.windows.net",
                  "core.windows.net",
                  "database.windows.net",
                  "datalake.azure.net",
                  "gallery.azure.com",
                  "graph.windows.net",
                  "login.microsoftonline.com",
                  "management.azure.com",
                  "management.core.windows.net",
                  "vault.azure.net"
                ],
                "excludedhosts": [
                  "schema.management.azure.com"
                ]
              }
            }
          }
        },
        "experimentalFeaturesWarning": true,
        "experimentalFeaturesEnabled": {
          "ociEnabled": false,
          "symbolicNameCodegen": false,
          "moduleExtensionConfigs": false,
          "resourceTypedParamsAndOutputs": false,
          "sourceMapping": false,
          "legacyFormatter": false,
          "testFramework": false,
          "assertions": false,
          "waitUntil": false,
          "localDeploy": false,
          "resourceInfoCodegen": false,
          "userDefinedConstraints": false,
          "deployCommands": false,
          "patch": false,
          "runtimeValuesInTagsAndSku": false,
          "azExtensionConfig": false,
          "artifactAliasesAndRedirects": false,
          "conditionalFlowAnalysis": false,
          "orchestration": false,
          "orchestration1p": false
        },
        "formatting": {
          "indentKind": "Space",
          "newlineKind": "LF",
          "insertFinalNewline": true,
          "indentSize": 2,
          "width": 120
        },
        "documentation": {
          "output": { "file": "README.md" },
          "template": {},
          "examples": {
            "sources": [
              {
                "path": "examples",
                "include": ["*.bicep", "**/main.bicep"],
                "exclude": ["**/dependencies*.bicep"]
              },
              {
                "path": "tests",
                "include": ["**/*.test.bicep"],
                "exclude": ["**/dependencies*.bicep"]
              }
            ],
            "reassignments": []
          }
        },
        "bicep": {}
      }
      """);
        }

        [TestMethod]
        public void GetBuiltInConfiguration_CoreLinterShouldDefaultToEnabled()
        {
            var configuration = BicepConfiguration.BuiltIn;

            configuration.Analyzers.GetValue<bool>("core.enabled", false).Should().Be(true, "Core linters should default to enabled");
        }

        [TestMethod]
        public void GetBuiltInConfiguration_DisableAllAnalyzers_ReturnsBuiltInConfigurationWithoutAnalyzerSettings()
        {
            // Arrange.
            var configuration = BicepConfiguration.BuiltIn.WithAllAnalyzersDisabled();

            // Assert.
            configuration.Should().HaveContents(/*lang=json,strict*/ """
      {
        "cloud": {
          "currentProfile": "AzureCloud",
          "profiles": {
            "AzureBleuCloud": {
              "resourceManagerEndpoint": "https://management.sovcloud-api.fr",
              "activeDirectoryAuthority": "https://login.sovcloud-identity.fr"
            },
            "AzureChinaCloud": {
              "resourceManagerEndpoint": "https://management.chinacloudapi.cn",
              "activeDirectoryAuthority": "https://login.chinacloudapi.cn"
            },
            "AzureCloud": {
              "resourceManagerEndpoint": "https://management.azure.com",
              "activeDirectoryAuthority": "https://login.microsoftonline.com"
            },
            "AzureUSGovernment": {
              "resourceManagerEndpoint": "https://management.usgovcloudapi.net",
              "activeDirectoryAuthority": "https://login.microsoftonline.us"
            }
          },
          "credentialPrecedence": [
            "AzureCLI",
            "AzurePowerShell"
          ]
        },
        "moduleAliases": {
          "ts": {},
          "br": {
            "public": {
              "registry": "mcr.microsoft.com",
              "modulePath": "bicep"
            }
          }
        },
        "moduleAliasesMock": {
         "br": {}
        },
        "extensions": {
            "az": "builtin:",
            "kubernetes": "builtin:"
        },
        "implicitExtensions": [
            "az"
        ],
        "analyzers": {},
        "experimentalFeaturesWarning": true,
        "experimentalFeaturesEnabled": {
          "ociEnabled": false,
          "symbolicNameCodegen": false,
          "resourceTypedParamsAndOutputs": false,
          "sourceMapping": false,
          "legacyFormatter": false,
          "testFramework": false,
          "assertions": false,
          "waitUntil": false,
          "localDeploy": false,
          "resourceInfoCodegen": false,
          "moduleExtensionConfigs": false,
          "userDefinedConstraints": false,
          "deployCommands": false,
          "patch": false,
          "runtimeValuesInTagsAndSku": false,
          "azExtensionConfig": false,
          "artifactAliasesAndRedirects": false,
          "conditionalFlowAnalysis": false,
          "orchestration": false,
          "orchestration1p": false
        },
        "formatting": {
          "indentKind": "Space",
          "newlineKind": "LF",
          "insertFinalNewline": true,
          "indentSize": 2,
          "width": 120
        },
        "documentation": {
          "output": { "file": "README.md" },
          "template": {},
          "examples": {
            "sources": [
              {
                "path": "examples",
                "include": ["*.bicep", "**/main.bicep"],
                "exclude": ["**/dependencies*.bicep"]
              },
              {
                "path": "tests",
                "include": ["**/*.test.bicep"],
                "exclude": ["**/dependencies*.bicep"]
              }
            ],
            "reassignments": []
          }
        },
        "bicep": {}
      }
      """);
        }

        [TestMethod]
        public void GetBuiltInConfiguration_DisableAnalyzers_ReturnsBuiltInConfiguration_WithSomeAnalyzersSetToLevelOff()
        {
            // Arrange.
            var configuration = BicepConfiguration.BuiltIn.WithAnalyzersDisabled("no-hardcoded-env-urls", "no-unused-vars");

            // Assert.
            configuration.Should().HaveContents(/*lang=json,strict*/ """
      {
        "cloud": {
          "currentProfile": "AzureCloud",
          "profiles": {
            "AzureBleuCloud": {
              "resourceManagerEndpoint": "https://management.sovcloud-api.fr",
              "activeDirectoryAuthority": "https://login.sovcloud-identity.fr"
            },
            "AzureChinaCloud": {
              "resourceManagerEndpoint": "https://management.chinacloudapi.cn",
              "activeDirectoryAuthority": "https://login.chinacloudapi.cn"
            },
            "AzureCloud": {
              "resourceManagerEndpoint": "https://management.azure.com",
              "activeDirectoryAuthority": "https://login.microsoftonline.com"
            },
            "AzureUSGovernment": {
              "resourceManagerEndpoint": "https://management.usgovcloudapi.net",
              "activeDirectoryAuthority": "https://login.microsoftonline.us"
            }
          },
          "credentialPrecedence": [
            "AzureCLI",
            "AzurePowerShell"
          ]
        },
        "moduleAliases": {
          "ts": {},
          "br": {
            "public": {
              "registry": "mcr.microsoft.com",
              "modulePath": "bicep"
            }
          }
        },
        "moduleAliasesMock": {
         "br": {}
        },
        "extensions": {
            "az": "builtin:",
            "kubernetes": "builtin:"
        },
        "implicitExtensions": [
            "az"
        ],
        "analyzers": {
          "core": {
            "verbose": false,
            "enabled": true,
            "rules": {
              "no-hardcoded-env-urls": {
                "level": "off",
                "disallowedhosts": [
                  "azuredatalakeanalytics.net",
                  "azuredatalakestore.net",
                  "batch.core.windows.net",
                  "core.windows.net",
                  "database.windows.net",
                  "datalake.azure.net",
                  "gallery.azure.com",
                  "graph.windows.net",
                  "login.microsoftonline.com",
                  "management.azure.com",
                  "management.core.windows.net",
                  "vault.azure.net"
                ],
                "excludedhosts": [
                  "schema.management.azure.com"
                ]
              },
              "no-unused-vars": {
                "level": "off"
              }
            }
          }
        },
        "experimentalFeaturesWarning": true,
        "experimentalFeaturesEnabled": {
          "ociEnabled": false,
          "symbolicNameCodegen": false,
          "resourceTypedParamsAndOutputs": false,
          "sourceMapping": false,
          "legacyFormatter": false,
          "testFramework": false,
          "assertions": false,
          "waitUntil": false,
          "localDeploy": false,
          "resourceInfoCodegen": false,
          "moduleExtensionConfigs": false,
          "userDefinedConstraints": false,
          "deployCommands": false,
          "patch": false,
          "runtimeValuesInTagsAndSku": false,
          "azExtensionConfig": false,
          "artifactAliasesAndRedirects": false,
          "conditionalFlowAnalysis": false,
          "orchestration": false,
          "orchestration1p": false
        },
        "formatting": {
          "indentKind": "Space",
          "newlineKind": "LF",
          "insertFinalNewline": true,
          "indentSize": 2,
          "width": 120
        },
        "documentation": {
          "output": { "file": "README.md" },
          "template": {},
          "examples": {
            "sources": [
              {
                "path": "examples",
                "include": ["*.bicep", "**/main.bicep"],
                "exclude": ["**/dependencies*.bicep"]
              },
              {
                "path": "tests",
                "include": ["**/*.test.bicep"],
                "exclude": ["**/dependencies*.bicep"]
              }
            ],
            "reassignments": []
          }
        },
        "bicep": {}
      }
      """);
        }

        [TestMethod]
        public void GetConfiguration_CustomConfigurationNotFound_ReturnsBuiltInConfiguration()
        {
            // Arrange.
            var fileExplorer = new InMemoryFileExplorer();
            var sut = new BicepConfigurationManager(fileExplorer, BicepTestConstants.TestCloudConfigurationTrustPolicy);
            var sourceFileUri = TestFileUri.FromInMemoryPath("path/to/nonexistent/main.bicep");

            // Act.
            var configuration = sut.GetEffectiveConfiguration(sourceFileUri);

            // Assert.
            configuration.Should().BeSameAs(BicepConfiguration.BuiltIn);
        }

        [TestMethod]
        public void GetConfiguration_InvalidCustomConfiguration_PropagatesFailedToParseConfigurationDiagnostic()
        {
            // Arrange.
            var fileSet = InMemoryTestFileSet.Create(("bicepconfig.json", ""));
            var sut = new BicepConfigurationManager(fileSet.FileExplorer, BicepTestConstants.TestCloudConfigurationTrustPolicy);

            // Act & Assert.
            var diagnostics = sut.GetEffectiveConfiguration(fileSet.GetUri("main.bicep")).GetDiagnostics().ToImmutableArray();
            diagnostics.Length.Should().Be(1);
            diagnostics[0].Level.Should().Be(DiagnosticLevel.Error);
            diagnostics[0].Message.Should().Be($"Failed to parse the contents of the Bicep configuration file \"{fileSet.GetUri("bicepconfig.json")}\" as valid JSON: The input does not contain any JSON tokens. Expected the input to start with a valid JSON token, when isFinalBlock is true. LineNumber: 0 | BytePositionInLine: 0.");
        }

        [TestMethod]
        public void GetConfiguration_ConfigurationFileNotReadable_PropagatesCouldNotLoadConfigurationDiagnostic()
        {
            // Arrange.
            var configFileUri = TestFileUri.FromMockFileSystemPath("bicepconfig.json");
            var mainFileUri = TestFileUri.FromMockFileSystemPath("main.bicep");
            var fileSystem = new MockFileSystem(new Dictionary<string, MockFileData>
            {
                [configFileUri.GetFilePath()] = new MockFileData("")
                {
                    AllowedFileShare = FileShare.None,
                },
            });

            var fileSet = new MockFileSystemTestFileSet(fileSystem);
            var sut = new BicepConfigurationManager(fileSet.FileExplorer, BicepTestConstants.TestCloudConfigurationTrustPolicy);

            // Act & Assert.
            var diagnostics = sut.GetEffectiveConfiguration(mainFileUri).GetDiagnostics().ToImmutableArray();
            diagnostics.Length.Should().Be(1);
            diagnostics[0].Level.Should().Be(DiagnosticLevel.Error);
            diagnostics[0].Message.Should().StartWith($"Could not load the Bicep configuration file \"{configFileUri}\":");
        }

        [TestMethod]
        public void GetBuiltInConfiguration_EnableExperimentalFeature_ReturnsBuiltInConfiguration_WithSelectedExperimentalFeatureEnabled()
        {
            // Arrange.
            var configuration = BicepConfiguration.BuiltIn;

            ExperimentalFeaturesEnabled experimentalFeaturesEnabled = new(
                OciEnabled: false,
                SymbolicNameCodegen: false,
                ResourceTypedParamsAndOutputs: false,
                SourceMapping: false,
                LegacyFormatter: false,
                TestFramework: false,
                Assertions: false,
                WaitUntil: false,
                LocalDeploy: false,
                ResourceInfoCodegen: false,
                ModuleExtensionConfigs: false,
                UserDefinedConstraints: false,
                DeployCommands: false,
                Patch: false,
                RuntimeValuesInTagsAndSku: false,
                AzExtensionConfig: false,
                ArtifactAliasesAndRedirects: false,
                ConditionalFlowAnalysis: false);

            configuration.WithExperimentalFeaturesEnabled(experimentalFeaturesEnabled).Should().HaveContents(/*lang=json,strict*/ """
            {
            "cloud": {
                "currentProfile": "AzureCloud",
                "profiles": {
                "AzureBleuCloud": {
                    "resourceManagerEndpoint": "https://management.sovcloud-api.fr",
                    "activeDirectoryAuthority": "https://login.sovcloud-identity.fr"
                },
                "AzureChinaCloud": {
                    "resourceManagerEndpoint": "https://management.chinacloudapi.cn",
                    "activeDirectoryAuthority": "https://login.chinacloudapi.cn"
                },
                "AzureCloud": {
                    "resourceManagerEndpoint": "https://management.azure.com",
                    "activeDirectoryAuthority": "https://login.microsoftonline.com"
                },
                "AzureUSGovernment": {
                    "resourceManagerEndpoint": "https://management.usgovcloudapi.net",
                    "activeDirectoryAuthority": "https://login.microsoftonline.us"
                }
                },
                "credentialPrecedence": [
                "AzureCLI",
                "AzurePowerShell"
                ]
            },
            "moduleAliases": {
                "ts": {},
                "br": {
                "public": {
                    "registry": "mcr.microsoft.com",
                    "modulePath": "bicep"
                }
                }
            },
            "moduleAliasesMock": {
             "br": {}
            },
            "extensions": {
                "kubernetes": "builtin:",
                "az": "builtin:"
            },
            "implicitExtensions": [
                "az"
            ],
            "analyzers": {
                "core": {
                "verbose": false,
                "enabled": true,
                "rules": {
                    "no-hardcoded-env-urls": {
                    "level": "warning",
                    "disallowedhosts": [
                        "azuredatalakeanalytics.net",
                        "azuredatalakestore.net",
                        "batch.core.windows.net",
                        "core.windows.net",
                        "database.windows.net",
                        "datalake.azure.net",
                        "gallery.azure.com",
                        "graph.windows.net",
                        "login.microsoftonline.com",
                        "management.azure.com",
                        "management.core.windows.net",
                        "vault.azure.net"
                    ],
                    "excludedhosts": [
                        "schema.management.azure.com"
                    ]
                    }
                }
                }
            },
            "experimentalFeaturesWarning": true,
            "experimentalFeaturesEnabled": {
                "ociEnabled": false,
                "symbolicNameCodegen": false,
                "resourceTypedParamsAndOutputs": false,
                "sourceMapping": false,
                "legacyFormatter": false,
                "testFramework": false,
                "assertions": false,
                "waitUntil": false,
                "localDeploy": false,
                "resourceInfoCodegen": false,
                "moduleExtensionConfigs": false,
                "userDefinedConstraints": false,
                "deployCommands": false,
                "patch": false,
                "runtimeValuesInTagsAndSku": false,
                "azExtensionConfig": false,
                "artifactAliasesAndRedirects": false,
                "conditionalFlowAnalysis": false,
                "orchestration": false,
                "orchestration1p": false
            },
            "formatting": {
                "indentKind": "Space",
                "newlineKind": "LF",
                "insertFinalNewline": true,
                "indentSize": 2,
                "width": 120
            },
            "documentation": {
                "output": { "file": "README.md" },
                "template": {},
                "examples": {
                    "sources": [
                        {
                            "path": "examples",
                            "include": ["*.bicep", "**/main.bicep"],
                            "exclude": ["**/dependencies*.bicep"]
                        },
                        {
                            "path": "tests",
                            "include": ["**/*.test.bicep"],
                            "exclude": ["**/dependencies*.bicep"]
                        }
                    ],
                    "reassignments": []
                }
            },
            "bicep": {}
            }
            """);
        }

        [TestMethod]
        public void GetConfiguration_IOExceptionWhenDiscoveringConfiguration_ReturnsDefaultConfigurationWithInfoDiagnostic()
        {
            // Arrange.
            var fileSystemMock = StrictMock.Of<IFileSystem>();
            fileSystemMock.Setup(x => x.Path.GetDirectoryName(It.IsAny<string>())).Returns("foo");
            fileSystemMock.Setup(x => x.Path.Combine(It.IsAny<string>(), It.IsAny<string>())).Returns("");
            fileSystemMock.Setup(x => x.Path.DirectorySeparatorChar).Returns('/');
            fileSystemMock.Setup(x => x.Path.GetFullPath(It.IsAny<string>())).Returns("/foo/bar");
            fileSystemMock.Setup(x => x.Path.GetFullPath(It.IsAny<string>(), It.IsAny<string>())).Returns("/bar/foo");
            fileSystemMock.Setup(x => x.Path.IsPathRooted(It.IsAny<string>())).Returns(false);
            fileSystemMock.Setup(x => x.File.Exists(It.IsAny<string>())).Throws(new IOException("Oops."));

            var fileExplorer = new FileSystemFileExplorer(fileSystemMock.Object);
            var sut = new BicepConfigurationManager(fileExplorer, BicepTestConstants.TestCloudConfigurationTrustPolicy);
            var configuration = sut.GetEffectiveConfiguration(new IOUri(IOUriScheme.File, "", "/foo/bar/main.bicep"));

            // Act & Assert.
            var diagnostics = configuration.GetDiagnostics().ToImmutableArray();
            diagnostics.Length.Should().Be(1);
            diagnostics[0].Level.Should().Be(DiagnosticLevel.Info);
            diagnostics[0].Message.Should().Be("Error scanning \"/foo/bar/\" for bicep configuration: Oops.");
            configuration.ToUtf8Json().Should().Be(BicepConfiguration.BuiltIn.ToUtf8Json());
        }

        [TestMethod]
        [DataRow("""
            {
              "cloud": {
                "currentProfile": "MyCloud"
              }
            }
            """, @"The cloud profile ""MyCloud"" does not exist. Available profiles include ""AzureBleuCloud"", ""AzureChinaCloud"", ""AzureCloud"", ""AzureUSGovernment"".")]
        [DataRow("""
            {
              "cloud": {
                "currentProfile": "MyCloud",
                "profiles": {
                  "MyCloud": {
                  }
                }
              }
            }
            """, @"The cloud profile ""MyCloud"" is invalid. The ""resourceManagerEndpoint"" property cannot be null or undefined.")]
        [DataRow("""
            {
              "cloud": {
                "currentProfile": "MyCloud",
                "profiles": {
                  "MyCloud": {
                    "resourceManagerEndpoint": "Not and URL"
                  }
                }
              }
            }
            """, @"The cloud profile ""MyCloud"" is invalid. The value of the ""resourceManagerEndpoint"" property ""Not and URL"" is not a valid URL.")]
        [DataRow("""
            {
              "cloud": {
                "currentProfile": "MyCloud",
                "profiles": {
                  "MyCloud": {
                    "resourceManagerEndpoint": "https://example.invalid"
                  }
                }
              }
            }
            """, @"The cloud profile ""MyCloud"" is invalid. The ""activeDirectoryAuthority"" property cannot be null or undefined.")]
        [DataRow("""
            {
              "cloud": {
                "currentProfile": "MyCloud",
                "profiles": {
                  "MyCloud": {
                    "resourceManagerEndpoint": "https://example.invalid",
                    "activeDirectoryAuthority": "Not an URL"
                  }
                }
              }
            }
            """, @"The cloud profile ""MyCloud"" is invalid. The value of the ""activeDirectoryAuthority"" property ""Not an URL"" is not a valid URL.")]
        public void GetConfiguration_InvalidCurrentCloudProfile_PropagatesConfigurationDiagnostic(string configurationContents, string expectedExceptionMessage)
        {
            // Arrange.
            var fileSet = InMemoryTestFileSet.Create(("bicepconfig.json", configurationContents));
            var sut = new BicepConfigurationManager(fileSet.FileExplorer, BicepTestConstants.TestCloudConfigurationTrustPolicy);

            // Act & Assert.
            var diagnostics = sut.GetEffectiveConfiguration(fileSet.GetUri("main.bicep")).GetDiagnostics().ToImmutableArray();
            diagnostics.Length.Should().Be(1);
            diagnostics[0].Level.Should().Be(DiagnosticLevel.Error);
            diagnostics[0].Message.Should().Be($"The Bicep configuration file \"{fileSet.GetUri("bicepconfig.json")}\" is invalid: {expectedExceptionMessage}");
        }

        [TestMethod]
        [DataRow("""
            {
              "cloud": {
                "credentialOptions": {
                    "managedIdentity": {
                        "type": "UserAssigned"
                    }
                }
              }
            }
            """, @"The managed-identity configuration is invalid. Either ""clientId"" or ""resourceId"" must be set for user-assigned identity.")]
        [DataRow("""
            {
              "cloud": {
                "credentialOptions": {
                    "managedIdentity": {
                        "type": "UserAssigned",
                        "clientId": "foo",
                        "resourceId": "bar"
                    }
                }
              }
            }
            """, @"The managed-identity configuration is invalid. ""clientId"" and ""resourceId"" cannot be set at the same time for user-assigned identity.")]
        [DataRow("""
            {
              "cloud": {
                "credentialOptions": {
                    "managedIdentity": {
                        "type": "UserAssigned",
                        "clientId": "foo"
                    }
                }
              }
            }
            """, @"The managed-identity configuration is invalid. ""clientId"" must be a GUID.")]
        [DataRow("""
            {
              "cloud": {
                "credentialOptions": {
                    "managedIdentity": {
                        "type": "UserAssigned",
                        "resourceId": "bar"
                    }
                }
              }
            }
            """, @"The managed-identity configuration is invalid. ""resourceId"" must be a valid Azure resource identifier.")]
        public void GetConfiguration_InvalidUserAssignedIdentityOptions_PropagatesConfigurationDiagnostic(string configurationContents, string expectedExceptionMessage)
        {
            // Arrange.
            var fileSet = InMemoryTestFileSet.Create(("bicepconfig.json", configurationContents));
            var sut = new BicepConfigurationManager(fileSet.FileExplorer, BicepTestConstants.TestCloudConfigurationTrustPolicy);


            // Act.
            var diagnostics = sut.GetEffectiveConfiguration(fileSet.GetUri("main.bicep")).GetDiagnostics().ToImmutableArray();

            // Assert.
            diagnostics.Length.Should().Be(1);
            diagnostics[0].Level.Should().Be(DiagnosticLevel.Error);
            diagnostics[0].Message.Should().Be($"The Bicep configuration file \"{fileSet.GetUri("bicepconfig.json")}\" is invalid: {expectedExceptionMessage}");
        }

        [TestMethod]
        [DataRow("repo")]
        [DataRow("re%20po")]
        public void GetConfiguration_ValidCustomConfiguration_OverridesBuiltInConfiguration(string root)
        {
            // Arrange.
            var fileSet = InMemoryTestFileSet.Create(
                ("modules", TestFileData.Directory),
                ("bicepconfig.json", """
                    {
                      "cloud": {
                        "currentProfile": "MyCloud",
                        "profiles": {
                          "MyCloud": {
                            "resourceManagerEndpoint": "https://bicep.example.com",
                            "activeDirectoryAuthority": "https://login.bicep.example.com"
                          }
                        },
                        "credentialPrecedence": [
                          "AzurePowerShell",
                          "VisualStudioCode"
                        ],
                        "credentialOptions": {
                          "managedIdentity": {
                            "type": "UserAssigned",
                            "clientId": "00000000-0000-0000-0000-000000000000"
                          }
                        }
                      },
                      "moduleAliases": {
                        "ts": {
                          "mySpecPath": {
                            "subscription": "B34C8680-F688-48C2-A44F-E1EFF5E01173"
                          }
                        },
                        "br": {
                          "myRegistry": {
                            "registry": "localhost:8000"
                          },
                          "myModulePath": {
                            "registry": "test.invalid",
                            "modulePath": "root/modules"
                          }
                        }
                      },
                      "analyzers": {
                        "core": {
                          "enabled": false,
                          "rules": {
                            "no-hardcoded-env-urls": {
                              "level": "warning",
                              "disallowedhosts": [
                                "datalake.azure.net",
                                "azuredatalakestore.net",
                                "azuredatalakeanalytics.net",
                                "vault.azure.net",
                                "asazure.windows.net",
                                "batch.core.windows.net"
                              ]
                            }
                          }
                        }
                      },
                      "cacheRootDirectory": "/home/username/.bicep/cache",
                      "experimentalFeaturesWarning": false,
                      "experimentalFeaturesEnabled": {
                        "ociEnabled": false
                      },
                      "formatting": {
                        "indentKind": "Space",
                        "newlineKind": "LF",
                        "insertFinalNewline": true,
                        "indentSize": 2,
                        "width": 80
                      }
                    }
                    """));
            var trustPolicy = CloudConfigurationTrustPolicy.FromEnvironmentValue("""
                [{
                  "resourceManagerEndpoint": "https://bicep.example.com",
                  "activeDirectoryAuthority": "https://login.bicep.example.com"
                }]
                """);
            var sut = new BicepConfigurationManager(fileSet.FileExplorer, trustPolicy);

            // Act.
            var configuration = sut.GetEffectiveConfiguration(fileSet.GetUri("modules/vnet.bicep"));

            // Assert.
            configuration.Should().HaveContents("""
                {
                  "cloud": {
                    "currentProfile": "MyCloud",
                    "profiles": {
                      "AzureBleuCloud": {
                        "resourceManagerEndpoint": "https://management.sovcloud-api.fr",
                        "activeDirectoryAuthority": "https://login.sovcloud-identity.fr"
                      },
                      "AzureChinaCloud": {
                        "resourceManagerEndpoint": "https://management.chinacloudapi.cn",
                        "activeDirectoryAuthority": "https://login.chinacloudapi.cn"
                      },
                      "AzureCloud": {
                        "resourceManagerEndpoint": "https://management.azure.com",
                        "activeDirectoryAuthority": "https://login.microsoftonline.com"
                      },
                      "AzureUSGovernment": {
                        "resourceManagerEndpoint": "https://management.usgovcloudapi.net",
                        "activeDirectoryAuthority": "https://login.microsoftonline.us"
                      },
                      "MyCloud": {
                        "resourceManagerEndpoint": "https://bicep.example.com",
                        "activeDirectoryAuthority": "https://login.bicep.example.com"
                      }
                    },
                    "credentialPrecedence": [
                      "AzurePowerShell",
                      "VisualStudioCode"
                    ],
                    "credentialOptions": {
                      "managedIdentity": {
                        "type": "UserAssigned",
                        "clientId": "00000000-0000-0000-0000-000000000000"
                      }
                    }
                  },
                  "moduleAliases": {
                    "ts": {
                      "mySpecPath": {
                        "subscription": "B34C8680-F688-48C2-A44F-E1EFF5E01173"
                      }
                    },
                    "br": {
                      "myModulePath": {
                        "registry": "test.invalid",
                        "modulePath": "root/modules"
                      },
                      "myRegistry": {
                        "registry": "localhost:8000"
                      },
                      "public": {
                        "registry": "mcr.microsoft.com",
                        "modulePath": "bicep"
                      }
                    }
                  },
                  "moduleAliasesMock": {
                   "br": {}
                  },
                  "extensions": {
                    "az": "builtin:",
                    "kubernetes": "builtin:"
                  },
                  "implicitExtensions": [
                    "az"
                  ],
                  "analyzers": {
                    "core": {
                      "verbose": false,
                      "enabled": false,
                      "rules": {
                        "no-hardcoded-env-urls": {
                          "level": "warning",
                          "disallowedhosts": [
                            "datalake.azure.net",
                            "azuredatalakestore.net",
                            "azuredatalakeanalytics.net",
                            "vault.azure.net",
                            "asazure.windows.net",
                            "batch.core.windows.net"
                          ],
                          "excludedhosts": [
                            "schema.management.azure.com"
                          ]
                        }
                      }
                    }
                  },
                  "cacheRootDirectory": "/home/username/.bicep/cache",
                  "experimentalFeaturesWarning": false,
                  "experimentalFeaturesEnabled": {
                    "ociEnabled": false,
                    "symbolicNameCodegen": false,
                    "resourceTypedParamsAndOutputs": false,
                    "sourceMapping": false,
                    "legacyFormatter": false,
                    "testFramework": false,
                    "assertions": false,
                    "waitUntil": false,
                    "localDeploy": false,
                    "resourceInfoCodegen": false,
                    "moduleExtensionConfigs": false,
                    "userDefinedConstraints": false,
                    "deployCommands": false,
                    "patch": false,
                    "runtimeValuesInTagsAndSku": false,
                    "azExtensionConfig": false,
                    "artifactAliasesAndRedirects": false,
                    "conditionalFlowAnalysis": false,
                    "orchestration": false,
                    "orchestration1p": false
                  },
                  "formatting": {
                    "indentKind": "Space",
                    "newlineKind": "LF",
                    "insertFinalNewline": true,
                    "indentSize": 2,
                    "width": 80
                  },
                  "documentation": {
                    "output": { "file": "README.md" },
                    "template": {},
                    "examples": {
                      "sources": [
                        {
                          "path": "examples",
                          "include": ["*.bicep", "**/main.bicep"],
                          "exclude": ["**/dependencies*.bicep"]
                        },
                        {
                          "path": "tests",
                          "include": ["**/*.test.bicep"],
                          "exclude": ["**/dependencies*.bicep"]
                        }
                      ],
                      "reassignments": []
                    }
                  },
                  "bicep": {}
                }
                """);
        }

        [TestMethod]
        public void Bicepconfig_resolution_is_a_merge_between_closest_bicepconfig_file_and_builtin_config()
        {
            // Verifies and clarifies the resolution behavior of bicepconfig.json per documentation (https://learn.microsoft.com/en-us/azure/azure-resource-manager/bicep/bicep-config):
            // > The configuration file closest to the Bicep file in the directory hierarchy is used.

            // Arrange.
            var fileSet = InMemoryTestFileSet.Create(
                ("repo/modules/bicepconfig.json", """
                    {}
                    """),
                ("repo/bicepconfig.json", """
                    {
                      "moduleAliases": {
                        "br": {
                          "public": {
                            "registry": "main.microsoft.com",
                            "modulePath": "bicep"
                          }
                        }
                      }
                    }
                    """));

            var sut = new BicepConfigurationManager(fileSet.FileExplorer, BicepTestConstants.TestCloudConfigurationTrustPolicy);

            // Act.
            var configuration = sut.GetEffectiveConfiguration(fileSet.GetUri("repo/modules/bicepconfig.json"));

            // Assert.
            configuration.ModuleAliases.TryGetOciArtifactModuleAlias("public").IsSuccess(out var moduleAlias).Should().BeTrue();
            moduleAlias!.Registry.Should().Be("mcr.microsoft.com");
        }

        [TestMethod]
        public void GetConfiguration_ModuleAliasesMock_SupersedesModuleAliasesForSameAlias()
        {
            // Arrange.
            var fileSet = InMemoryTestFileSet.Create(("bicepconfig.json", """
                {
                  "moduleAliases": {
                    "br": {
                      "myAlias": { "registry": "real.azurecr.io", "modulePath": "real/path" }
                    }
                  },
                  "moduleAliasesMock": {
                    "br": {
                      "myAlias": { "mapToFilePath": "mock/path" }
                    }
                  }
                }
                """));
            var sut = new BicepConfigurationManager(fileSet.FileExplorer, BicepTestConstants.TestCloudConfigurationTrustPolicy);

            // Act.
            var configuration = sut.GetEffectiveConfiguration(fileSet.GetUri("main.bicep"));

            // Assert.
            configuration.ModuleAliasesMock.TryGetOciArtifactModuleAliasMock("myAlias").IsSuccess(out var mockAlias).Should().BeTrue();
            mockAlias!.MapToFilePath.Should().Be("mock/path");

            // The merged view should expose the mock definition without throwing on duplicate keys.
            var mocks = configuration.ModuleAliasesMock.GetOciArtifactModuleAliasesMock();
            mocks.Should().ContainKey("myAlias");
            mocks["myAlias"].MapToFilePath.Should().Be("mock/path");
        }

        [TestMethod]
        public void GetConfiguration_ModuleAliasesMock_FallsBackToModuleAliasesWhenAliasNotInMock()
        {
            // Arrange.
            var fileSet = InMemoryTestFileSet.Create(("bicepconfig.json", """
                {
                  "moduleAliases": {
                    "br": {
                      "myAlias": { "registry": "real.azurecr.io" }
                    }
                  },
                  "moduleAliasesMock": {
                    "br": {
                      "otherAlias": { "mapToFilePath": "mock/path" }
                    }
                  }
                }
                """));
            var sut = new BicepConfigurationManager(fileSet.FileExplorer, BicepTestConstants.TestCloudConfigurationTrustPolicy);

            // Act.
            var configuration = sut.GetEffectiveConfiguration(fileSet.GetUri("main.bicep"));

            // Assert.
            configuration.ModuleAliases.TryGetOciArtifactModuleAlias("myAlias").IsSuccess(out var alias).Should().BeTrue();
            alias!.Registry.Should().Be("real.azurecr.io");
        }
    }
}
