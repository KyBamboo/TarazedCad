// Starts the .NET runtime and runs the program (under Node: `node main.mjs` in the app bundle).
import { dotnet } from './_framework/dotnet.js'
await dotnet.withDiagnosticTracing(false).create();
await dotnet.run();
