var builder = DistributedApplication.CreateBuilder(args);

var events = builder.AddPostgres("postgres")
    .WithDataVolume()
    .AddDatabase("events");

builder.AddDotnetProject("meetup", "../Meetup/Meetup.csproj", options => options.ExcludeLaunchProfile = true)
    .WithHttpEndpoint()
    .WithReference(events, connectionName: "Postgres")
    .WaitFor(events);

builder.Build().Run();
