# Third-Party Notices

RanaImageTool 5.2.2 includes or depends on the following third-party packages. Versions below are the resolved versions recorded by the locked restore and by `dotnet list package --include-transitive`. Links point to the package license and project sources.

## Main project (RanaImageTool)

| Package | Version | License | Links |
| --- | --- | --- | --- |
| ExifLibNet | 2.1.4 | MIT | [License](https://www.nuget.org/packages/ExifLibNet/2.1.4/license) · [Project](https://github.com/oozcitak/exiflibrary) |
| Microsoft.Extensions.DependencyInjection | 11.0.1 | MIT | [License](https://www.nuget.org/packages/Microsoft.Extensions.DependencyInjection/11.0.1/license) · [Project](https://github.com/dotnet/runtime) |
| Microsoft.Extensions.DependencyInjection.Abstractions | 11.0.1 | MIT | [License](https://www.nuget.org/packages/Microsoft.Extensions.DependencyInjection.Abstractions/11.0.1/license) · [Project](https://github.com/dotnet/runtime) |
| Microsoft.IO.RecyclableMemoryStream | 4.0.1 | MIT | [License](https://www.nuget.org/packages/Microsoft.IO.RecyclableMemoryStream/4.0.1/license) · [Project](https://github.com/Microsoft/Microsoft.IO.RecyclableMemoryStream) |
| Microsoft.NETCore.Platforms | 1.1.0 | Microsoft .NET Library License | [License](https://www.nuget.org/packages/Microsoft.NETCore.Platforms/1.1.0/license) · [Project](https://dotnet.microsoft.com/) |
| NETStandard.Library | 1.6.1 | Microsoft .NET Library License | [License](https://www.nuget.org/packages/NETStandard.Library/1.6.1/license) · [Project](https://dotnet.microsoft.com/) |
| SixLabors.ImageSharp | 4.1.4 | Six Labors Split License 1.0 (Apache-2.0 or commercial) | [License](https://www.nuget.org/packages/SixLabors.ImageSharp/4.1.4/license) · [Project](https://github.com/SixLabors/ImageSharp) |
| Spectre.Console | 0.58.0 | MIT | [License](https://www.nuget.org/packages/Spectre.Console/0.58.0/license) · [Project](https://github.com/spectreconsole/spectre.console) |
| Spectre.Console.Ansi | 0.58.0 | MIT | [License](https://www.nuget.org/packages/Spectre.Console.Ansi/0.58.0/license) · [Project](https://github.com/spectreconsole/spectre.console) |
| Spectre.Console.Cli | 0.58.0 | MIT | [License](https://www.nuget.org/packages/Spectre.Console.Cli/0.58.0/license) · [Project](https://github.com/spectreconsole/spectre.console.cli) |
| System.IO.Hashing | 11.0.1 | MIT | [License](https://www.nuget.org/packages/System.IO.Hashing/11.0.1/license) · [Project](https://github.com/dotnet/runtime) |

## Test project (tests/RanaImageTool.Tests)

The test project also references the main project, so the main-project packages above are part of its resolved dependency graph. The following packages are additionally introduced by the test project and its transitive dependencies:

| Package | Version | License | Links |
| --- | --- | --- | --- |
| Microsoft.CodeCoverage | 18.13.0 | MIT | [License](https://www.nuget.org/packages/Microsoft.CodeCoverage/18.13.0/license) · [Project](https://github.com/microsoft/vstest) |
| Microsoft.NET.Test.Sdk | 18.13.0 | MIT | [License](https://www.nuget.org/packages/Microsoft.NET.Test.Sdk/18.13.0/license) · [Project](https://github.com/microsoft/vstest) |
| Microsoft.TestPlatform.ObjectModel | 18.13.0 | MIT | [License](https://www.nuget.org/packages/Microsoft.TestPlatform.ObjectModel/18.13.0/license) · [Project](https://github.com/microsoft/vstest) |
| Microsoft.TestPlatform.TestHost | 18.13.0 | MIT | [License](https://www.nuget.org/packages/Microsoft.TestPlatform.TestHost/18.13.0/license) · [Project](https://github.com/microsoft/vstest) |
| xunit | 2.9.3 | Apache-2.0 | [License](https://www.nuget.org/packages/xunit/2.9.3/license) · [Project](https://github.com/xunit/xunit) |
| xunit.abstractions | 2.0.3 | Apache-2.0 | [License](https://raw.githubusercontent.com/xunit/xunit/master/license.txt) · [Project](https://github.com/xunit/xunit) |
| xunit.analyzers | 1.18.0 | Apache-2.0 | [License](https://www.nuget.org/packages/xunit.analyzers/1.18.0/license) · [Project](https://github.com/xunit/xunit) |
| xunit.assert | 2.9.3 | Apache-2.0 | [License](https://www.nuget.org/packages/xunit.assert/2.9.3/license) · [Project](https://github.com/xunit/xunit) |
| xunit.core | 2.9.3 | Apache-2.0 | [License](https://www.nuget.org/packages/xunit.core/2.9.3/license) · [Project](https://github.com/xunit/xunit) |
| xunit.extensibility.core | 2.9.3 | Apache-2.0 | [License](https://www.nuget.org/packages/xunit.extensibility.core/2.9.3/license) · [Project](https://github.com/xunit/xunit) |
| xunit.extensibility.execution | 2.9.3 | Apache-2.0 | [License](https://www.nuget.org/packages/xunit.extensibility.execution/2.9.3/license) · [Project](https://github.com/xunit/xunit) |
| xunit.runner.visualstudio | 4.0.2 | Apache-2.0 | [License](https://www.nuget.org/packages/xunit.runner.visualstudio/4.0.2/license) · [Project](https://github.com/xunit/xunit) |

## Six Labors license key

`sixlabors.lic` is a repository build credential for Six Labors ImageSharp 4.1.4. It is not included in the RanaImageTool NuGet package or release assets. The project validates its expiry with `scripts/check-sixlabors-license.sh`; the key value is never printed by the build checks.
