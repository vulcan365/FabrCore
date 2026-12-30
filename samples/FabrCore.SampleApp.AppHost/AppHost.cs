var builder = DistributedApplication.CreateBuilder(args);

builder.AddDotnetProject("fabrcore-sample-app", "../FabrCore.SampleApp/FabrCore.SampleApp.csproj");

builder.Build().Run();
