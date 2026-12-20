using System.Diagnostics;
using System.Diagnostics.Metrics;
using LinqToDB.Data;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using VsaTemplate.Web.Database;
using VsaTemplate.Web.Tests.Fixtures;

namespace VsaTemplate.Web.Tests;

public sealed class DatabaseTelemetryTests(ApplicationFactoryFixture fixture)
{
	private const string InstrumentationName = "VsaTemplate.Database";

	[Fact]
	public async Task SqlCommandsEmitCorrelatedSpansAndDurationsWithBoundedTags()
	{
		var token = TestContext.Current.CancellationToken;
		using var parent = new Activity("database telemetry test");
		parent.SetIdFormat(ActivityIdFormat.W3C).Start();
		var spans = new List<Activity>();
		using var activities = new ActivityListener
		{
			ShouldListenTo = static source => source.Name == InstrumentationName,
			Sample = static (ref _) => ActivitySamplingResult.AllDataAndRecorded,
			ActivityStopped = activity =>
			{
				if (activity.ParentSpanId == parent.SpanId && activity.TraceId == parent.TraceId)
					spans.Add(activity);
			},
		};
		ActivitySource.AddActivityListener(activities);

		var durations = new List<(double Seconds, string? Unit, TagList Tags)>();
		using var metrics = new MeterListener
		{
			InstrumentPublished = static (instrument, listener) =>
			{
				if (instrument.Meter.Name == InstrumentationName && instrument.Name == "db.client.operation.duration")
					listener.EnableMeasurementEvents(instrument);
			},
		};
		metrics.SetMeasurementEventCallback<double>(
			(instrument, seconds, tags, _) =>
			{
				if (ReferenceEquals(Activity.Current, parent))
					durations.Add((seconds, instrument.Unit, new TagList(tags)));
			}
		);
		metrics.Start();

		await using var scope = fixture.CreateServiceScope();
		var db = scope.ServiceProvider.GetRequiredService<DbContext>();

		Assert.Equal(
			"sample value",
			await db.ExecuteAsync<string>(
				"-- query comment\n/* another comment */ select @value;",
				new DataParameter("value", "sample value"),
				token
			)
		);
		await Assert.ThrowsAsync<SqlException>(() => db.ExecuteAsync<int>("SELECT [missing_column];", token));

		Assert.Collection(
			durations,
			duration => AssertDuration(duration),
			duration => AssertDuration(duration, "database_error")
		);
		Assert.Collection(spans, span => AssertSpan(span), span => AssertSpan(span, "database_error"));
	}

	private static void AssertDuration((double Seconds, string? Unit, TagList Tags) duration, string? error = null)
	{
		Assert.Equal("s", duration.Unit);
		Assert.True(duration.Seconds >= 0);
		AssertTags(duration.Tags, error);
	}

	private static void AssertSpan(Activity span, string? error = null)
	{
		Assert.Equal("SELECT", span.DisplayName);
		Assert.Equal(ActivityKind.Client, span.Kind);
		Assert.Equal(error is null ? ActivityStatusCode.Unset : ActivityStatusCode.Error, span.Status);
		Assert.Null(span.StatusDescription);
		Assert.Empty(span.Events);
		AssertTags(span.TagObjects, error);
	}

	private static void AssertTags(IEnumerable<KeyValuePair<string, object?>> tags, string? error)
	{
		var values = tags.ToDictionary(tag => tag.Key, tag => tag.Value, StringComparer.Ordinal);
		Assert.Equal(error is null ? 2 : 3, values.Count);
		Assert.Equal("microsoft.sql_server", values["db.system.name"]);
		Assert.Equal("SELECT", values["db.operation.name"]);
		if (error is not null)
			Assert.Equal(error, values["error.type"]);
	}
}
