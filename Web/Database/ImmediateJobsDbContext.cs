using Immediate.Injections.Shared;
using LinqToDB.Data;
using Microsoft.Extensions.Options;
using VsaTemplate.Web.Infrastructure.Telemetry;

namespace VsaTemplate.Web.Database;

[RegisterTransient]
public sealed class ImmediateJobsDbContext(IOptionsSnapshot<DbContextOptions> options) : DataConnection(
	DbContext.CreateDataOptions(options.Value.ConnectionString)
		.WithImmediateJobsDatabaseTelemetry()
);
