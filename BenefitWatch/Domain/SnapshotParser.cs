using BenefitWatch.Infrastructure;
using System.Text.Json.Nodes;
using Serilog;

namespace BenefitWatch.Domain;

/// <summary>
/// Turns the three raw API responses into a <see cref="Snapshot"/>. Parsing is deliberately
/// tolerant: a missing or oddly typed field gives null rather than an exception.
/// </summary>
internal static class SnapshotParser
{
    // Which field holds a benefit's name is a best guess. The first non-empty one wins; otherwise the benefit is labelled "Benefit 1", "Benefit 2", ...
    private static readonly string[] BenefitLabelKeys =
        ["benefitName", "name", "benefitType", "type", "description", "displayName", "title"];

    public static Snapshot Parse(JsonNode? client, JsonNode? appointments, JsonNode? benefits, DateTimeOffset now)
    {
        var benefitList = new List<BenefitInfo>();
        if (SafeJson.Property(benefits, "benefits") is JsonArray benefitArray)
        {
            var index = 0;
            foreach (var item in benefitArray)
            {
                index++;
                if (item is null)
                {
                    continue;
                }

                var label = BenefitLabelKeys
                    .Select(key => SafeJson.AsString(SafeJson.Property(item, key)))
                    .FirstOrDefault(candidate => !string.IsNullOrWhiteSpace(candidate));
                if (label is null)
                {
                    Log.Debug("Benefit {Index} has no name field, so it is listed by number.", index);
                    label = $"Benefit {index}";
                }

                var amount = SafeJson.AsDecimal(SafeJson.Property(item, "bankPaymentAmount"));
                if (amount is null)
                {
                    Log.Debug("Benefit {Index} has no readable payment amount.", index);
                }

                var nextPayment = NzTime.Parse(SafeJson.AsString(SafeJson.Property(item, "nextPaymentDate")));
                if (nextPayment is null)
                {
                    Log.Debug("Benefit {Index} has no readable next payment date.", index);
                }

                benefitList.Add(new BenefitInfo(label, amount, nextPayment));
            }
        }
        else
        {
            Log.Warning("The benefits response has no list of benefits. The website may have changed.");
        }

        var appointmentList = new List<AppointmentInfo>();
        if (SafeJson.Property(appointments, "appointments") is JsonArray appointmentArray)
        {
            foreach (var item in appointmentArray)
            {
                if (item is null)
                {
                    continue;
                }

                var rawDate = SafeJson.AsString(SafeJson.Property(item, "date"));
                var location = SafeJson.Property(item, "location");
                var topic = SafeJson.AsString(SafeJson.Property(item, "topic"));
                var id = SafeJson.AsString(SafeJson.Property(item, "id")) ?? $"{rawDate}|{topic}";
                var date = NzTime.Parse(rawDate);
                if (date is null)
                {
                    Log.Debug("Appointment {Index} has no readable date.", appointmentList.Count + 1);
                }

                appointmentList.Add(new AppointmentInfo(
                    id,
                    date,
                    rawDate,
                    topic,
                    SafeJson.AsString(SafeJson.Property(item, "personMeeting")),
                    SafeJson.AsString(SafeJson.Property(location, "name")),
                    NzTime.Parse(SafeJson.AsString(SafeJson.Property(item, "endDate"))),
                    JoinAddress(SafeJson.Property(location, "address"))));
            }
        }

        else
        {
            Log.Warning("The appointments response has no list of appointments. The website may have changed.");
        }

        var trafficLight = SafeJson.AsString(SafeJson.Property(client, "trafficLightStatus"));
        if (trafficLight is null)
        {
            Log.Debug("The client response has no traffic light status.");
        }

        return new Snapshot(now, benefitList, appointmentList, trafficLight);
    }

    /// <summary>The service sends the address as a list of lines, e.g. ["Linwood","Christchurch"].</summary>
    private static string? JoinAddress(JsonNode? address)
    {
        if (address is JsonArray lines)
        {
            var parts = lines
                .Select(SafeJson.AsString)
                .Where(line => !string.IsNullOrWhiteSpace(line))
                .Select(line => line!.Trim())
                .ToList();
            return parts.Count == 0 ? null : string.Join(", ", parts);
        }

        var single = SafeJson.AsString(address);
        return string.IsNullOrWhiteSpace(single) ? null : single.Trim();
    }
}