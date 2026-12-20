using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using LinqToDB;
using LinqToDB.Data;

namespace VsaTemplate.Web.Infrastructure.Telemetry;

internal static class DatabaseTelemetry
{
	public const string InstrumentationName = "VsaTemplate.Database";
	public const string DurationName = "db.client.operation.duration";

	private static readonly ActivitySource Activities = new(InstrumentationName);
	private static readonly Meter Meter = new(InstrumentationName);
	private static readonly Histogram<double> CommandDuration = Meter.CreateHistogram<double>(
		DurationName,
		unit: "s",
		description: "Database command execution time."
	);

	private static readonly string[] SqlOperations = ["SELECT", "INSERT", "UPDATE", "DELETE", "MERGE", "EXECUTE"];

	public static DataOptions WithDatabaseTelemetry(this DataOptions options) =>
		CommandDuration.Enabled || Activities.HasListeners()
			? options.UseTracing(TraceLevel.Info, ObserveCommand)
			: options;

	private static void ObserveCommand(TraceInfo trace)
	{
		if (trace.TraceInfoStep is not (TraceInfoStep.AfterExecute or TraceInfoStep.Error)
			|| trace.Operation is not (TraceOperation.ExecuteReader or TraceOperation.ExecuteNonQuery
				or TraceOperation.ExecuteScalar or TraceOperation.BulkCopy)
			|| trace.ExecutionTime is not { } elapsed
			|| (!CommandDuration.Enabled && !Activities.HasListeners()))
		{
			return;
		}

		var operation = trace.Operation == TraceOperation.BulkCopy ? "INSERT" : GetOperation(trace.Command);
		var tags = new TagList
		{
			{ "db.system.name", "microsoft.sql_server" },
			{ "db.operation.name", operation },
		};

		var failed = trace.TraceInfoStep == TraceInfoStep.Error;
		if (failed)
			tags.Add("error.type", trace.Exception is OperationCanceledException ? "canceled" : "database_error");

		CommandDuration.Record(elapsed.TotalSeconds, tags);

		// Completion supplies the command timestamps and still runs inside the caller's activity.
		if (trace.StartTime is not { } startedAt)
			return;

		using var activity = Activities.StartActivity(
			operation,
			ActivityKind.Client,
			Activity.Current?.Context ?? default,
			tags,
			startTime: new DateTimeOffset(startedAt)
		);

		if (failed)
			activity?.SetStatus(ActivityStatusCode.Error);

		activity?.SetEndTime(startedAt + elapsed);
	}

	private static string GetOperation(DbCommand? command)
	{
		if (command is null)
			return "other";

		if (command.CommandType == CommandType.StoredProcedure)
			return "EXECUTE";

		// Classify only the leading SQL keyword. Telemetry uses the fixed operation names above.
		var sql = command.CommandText.AsSpan();
		sql = sql[..Math.Min(sql.Length, 256)].TrimStart();

		while (true)
		{
			int commentEnd;
			if (sql.StartsWith("--", StringComparison.Ordinal))
			{
				commentEnd = sql.IndexOfAny('\r', '\n');
			}
			else if (sql.StartsWith("/*", StringComparison.Ordinal))
			{
				var end = sql[2..].IndexOf("*/", StringComparison.Ordinal);
				commentEnd = end < 0 ? -1 : end + 4;
			}
			else
			{
				break;
			}

			if (commentEnd < 0)
				return "other";

			sql = sql[commentEnd..].TrimStart();
		}

		var keywordLength = 0;
		while (keywordLength < sql.Length && (char.IsLetterOrDigit(sql[keywordLength]) || sql[keywordLength] == '_'))
			keywordLength++;

		var keyword = sql[..keywordLength];
		if (keyword.Equals("EXEC", StringComparison.OrdinalIgnoreCase))
			return "EXECUTE";

		foreach (var operation in SqlOperations)
		{
			if (keyword.Equals(operation, StringComparison.OrdinalIgnoreCase))
				return operation;
		}

		return "other";
	}
}
