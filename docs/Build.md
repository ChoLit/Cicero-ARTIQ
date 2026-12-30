# Building on Windows

Install Visual Studio 2022 Build Tools with desktop .NET tools and the .NET Framework 4.8 targeting pack. Use Developer PowerShell in the repository root.

    msbuild WordGenerator\Cicero.csproj /p:Configuration=Release
    powershell -NoProfile -File tests\Smoke.ps1

The client is x86. It builds DataStructures, dotMath and CiceroRepeat from source. For deployment, use the files in WordGenerator/bin/Release together. The prebuilt distribution renames WordGenerator.exe and WordGenerator.exe.config to Cicero - ARTIQ.exe and Cicero - ARTIQ.exe.config. Do not mix assemblies from different builds.

The default project writes file logs. For optional MySQL export, provide your licensed, compatible Oracle Connector/NET assembly as Dependencies/MySql.Data.dll and rebuild. Include the appropriate driver in your deployment. The public build reports an error if database export is requested without it.

Install a compatible ARTIQ toolchain separately on the control PC. Set the CICERO_ARTIQ_BIN environment variable before launching Cicero to point to the directory containing artiq_run.exe and artiq_coremgmt.exe. Check the generated code against your installed ARTIQ release. The trigger path uses the internal TTL driver method _set_sensitivity, which can vary across versions.

## Optional Atticus server

Use a compatible existing server or provide the appropriate vendor SDKs and bitstream in Dependencies/Atticus-x64. See AtticusServer/Atticus.csproj for the exact file list. Build AtticusServer/Atticus.csproj or the full WordGenerator.sln only when those files are available. Install the correct NI runtime and hardware drivers on the server PC. Never copy x86 client drivers into the x64 server folder.

No experiment configurations, vendor binaries, server bitstreams or credentials are included. The original .NET serialization and remoting interfaces require trusted input.
