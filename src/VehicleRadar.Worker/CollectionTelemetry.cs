using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace VehicleRadar.Worker;

internal static class CollectionTelemetry
{
    public const string Name = "VehicleRadar.Collection";
    public static readonly ActivitySource Activity = new(Name);
    public static readonly Meter Meter = new(Name);
    public static readonly Counter<int> Runs = Meter.CreateCounter<int>("radar.collection.runs");
    public static readonly Counter<int> Listings = Meter.CreateCounter<int>("radar.collection.listings");
    public static readonly Histogram<double> Duration = Meter.CreateHistogram<double>("radar.collection.duration", "s");
    public static readonly Counter<int> HttpResponses = Meter.CreateCounter<int>("radar.collection.http.responses");
    public static readonly Histogram<double> HttpDuration = Meter.CreateHistogram<double>("radar.collection.http.duration", "s");
}
