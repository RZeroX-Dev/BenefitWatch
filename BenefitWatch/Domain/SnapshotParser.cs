using BenefitWatch.Infrastructure;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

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

    public static Snapshot Parse(JsonNode? client, JsonNode? appointments, JsonNode? benefits, DateTimeOffset now, ILogger? logger = null)
    {
        logger ??= NullLogger.Instance;

        var benefitList = new List<BenefitInfo>();
        if (SafeJson.Property(benefits, "benefits") is JsonArray benefitArray)
        {
            var index = 0;
            foreach (var item in benefitArray)
            {
                index++;
                if (item is null)
                {
                    logger.LogDebug("Benefit {Index} is empty, so it is skipped.", index);
                    continue;
                }

                var labelKey = BenefitLabelKeys
                    .FirstOrDefault(key => !string.IsNullOrWhiteSpace(SafeJson.AsString(SafeJson.Property(item, key))));
                string label;
                if (labelKey is null)
                {
                    logger.LogDebug("Benefit {Index} has no name field, so it is listed by number.", index);
                    label = $"Benefit {index}";
                }
                else
                {
                    logger.LogTrace("Benefit {Index} takes its name from the {Field} field.", index, labelKey);
                    label = SafeJson.AsString(SafeJson.Property(item, labelKey))!;
                }

                var amount = SafeJson.AsDecimal(SafeJson.Property(item, "bankPaymentAmount"));
                ReportIfMissing(logger, amount is null, item, "bankPaymentAmount", "Benefit", index);

                var nextPayment = NzTime.Parse(SafeJson.AsString(SafeJson.Property(item, "nextPaymentDate")));
                ReportIfMissing(logger, nextPayment is null, item, "nextPaymentDate", "Benefit", index);

                benefitList.Add(new BenefitInfo(label, amount, nextPayment));
            }
        }
        else
        {
            logger.LogWarning("The benefits response has no list of benefits. The website may have changed.");
        }

        var appointmentList = new List<AppointmentInfo>();
        if (SafeJson.Property(appointments, "appointments") is JsonArray appointmentArray)
        {
            var index = 0;
            foreach (var item in appointmentArray)
            {
                index++;
                if (item is null)
                {
                    logger.LogDebug("Appointment {Index} is empty, so it is skipped.", index);
                    continue;
                }

                var rawDate = SafeJson.AsString(SafeJson.Property(item, "date"));
                var location = SafeJson.Property(item, "location");
                var topic = SafeJson.AsString(SafeJson.Property(item, "topic"));

                var id = SafeJson.AsString(SafeJson.Property(item, "id"));
                if (id is null)
                {
                    logger.LogDebug("Appointment {Index} has no id, so its date and topic identify it.", index);
                    id = $"{rawDate}|{topic}";
                }

                var date = NzTime.Parse(rawDate);
                ReportIfMissing(logger, date is null, item, "date", "Appointment", index);

                var endDate = NzTime.Parse(SafeJson.AsString(SafeJson.Property(item, "endDate")));
                ReportIfMissing(logger, endDate is null, item, "endDate", "Appointment", index);

                appointmentList.Add(new AppointmentInfo(
                    id,
                    date,
                    rawDate,
                    topic,
                    SafeJson.AsString(SafeJson.Property(item, "personMeeting")),
                    SafeJson.AsString(SafeJson.Property(location, "name")),
                    endDate,
                    JoinAddress(SafeJson.Property(location, "address"))));
            }
        }
        else
        {
            logger.LogWarning("The appointments response has no list of appointments. The website may have changed.");
        }

        var trafficLight = SafeJson.AsString(SafeJson.Property(client, "trafficLightStatus"));
        if (trafficLight is null)
        {
            logger.LogDebug("The client response has no traffic light status.");
        }

        return new Snapshot(now, benefitList, appointmentList, trafficLight);
    }

    /// <summary>
    /// Says why a value was left out. A field that is there but can't be read is a warning; one that simply
    /// isn't there can be normal.
    /// </summary>
    private static void ReportIfMissing(ILogger logger, bool missing, JsonNode item, string field, string kind, int index)
    {
        if (!missing)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(SafeJson.Property(item, field)?.ToString()))
        {
            logger.LogDebug("{Kind} {Index} has no {Field}.", kind, index, field);
        }
        else
        {
            logger.LogWarning("{Kind} {Index} has a {Field} that could not be read.", kind, index, field);
        }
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