using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using VsaTemplate.Web.Infrastructure.Telemetry;

namespace VsaTemplate.Web.Infrastructure.Startup;

internal static class TelemetryStartupExtensions
{
	public static void ConfigureOpenTelemetry(this WebApplicationBuilder builder)
	{
		if (string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
			return;

		var serviceName = builder.Configuration["OTEL_SERVICE_NAME"] ?? "VsaTemplate";

		builder.Services.AddOpenTelemetry()
			.ConfigureResource(resource => resource.AddService(serviceName))
			.WithTracing(
				tracing => tracing
					.AddAspNetCoreInstrumentation()
					.AddSource(DatabaseTelemetry.InstrumentationName)
					.AddSource("Immediate.Jobs")
					.AddOtlpExporter()
			)
			.WithMetrics(
				metrics => metrics
					.AddMeter(DatabaseTelemetry.InstrumentationName)
					.AddView(
						DatabaseTelemetry.DurationName,
						new ExplicitBucketHistogramConfiguration
						{
							Boundaries =
							[
								0.0005, 0.001, 0.002, 0.004, 0.008, 0.016, 0.032, 0.064,
								0.125, 0.25, 0.5, 1, 2, 5, 10, 30,
							],
						}
					)
					.AddOtlpExporter()
			);
	}
}
