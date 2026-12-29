using System.Text.RegularExpressions;

/// <summary>
/// Bộ thực thi truy vấn GraphQL tối giản cho thực thể chuyến xe trong Trip.Api,
/// hỗ trợ chọn trường (field selection) và truy vấn lồng cho passenger/driver.
/// </summary>
static class TripGraphqlExecutor
{
    private static readonly HashSet<string> SupportedTripScalarFields = new(StringComparer.Ordinal)
    {
        "id",
        "userId",
        "driverId",
        "pickupLocation",
        "dropoffLocation",
        "status",
        "createdAt",
        "updatedAt"
    };

    private static readonly HashSet<string> SupportedPassengerFields = new(StringComparer.Ordinal)
    {
        "id",
        "fullName"
    };

    private static readonly HashSet<string> SupportedDriverFields = new(StringComparer.Ordinal)
    {
        "id",
        "fullName",
        "licensePlate",
        "isAvailable"
    };

    public static GraphqlResponse Execute(
        string? query,
        IReadOnlyList<TripDto> trips,
        IReadOnlyList<PassengerDto> passengers,
        IReadOnlyList<DriverDto> drivers)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return GraphqlResponse.FromError("Truy van GraphQL khong duoc rong.");
        }

        if (!TryExtractTripsBody(query, out var body))
        {
            return GraphqlResponse.FromError(
                "Truy van can co dang: query { trips { id status } }.");
        }

        if (!TryParseSelectionSet(body, out var selections, out var parseError))
        {
            return GraphqlResponse.FromError(parseError!);
        }

        if (selections.Count == 0)
        {
            return GraphqlResponse.FromError(
                "Truy van can chon it nhat mot truong trong trips { ... }.");
        }

        var validationError = ValidateSelections(selections);
        if (validationError is not null)
        {
            return GraphqlResponse.FromError(validationError);
        }

        var passengerMap = passengers.ToDictionary(p => p.Id, StringComparer.Ordinal);
        var driverMap = drivers.ToDictionary(d => d.Id, StringComparer.Ordinal);

        var shapedTrips = trips
            .OrderByDescending(t => t.CreatedAt)
            .Select(t => ShapeTrip(t, selections, passengerMap, driverMap))
            .ToArray();

        return GraphqlResponse.FromData(new Dictionary<string, object?>
        {
            ["trips"] = shapedTrips
        });
    }

    private static bool TryExtractTripsBody(string query, out string body)
    {
        body = string.Empty;
        var match = Regex.Match(query, @"\btrips\s*\{", RegexOptions.IgnoreCase);
        if (!match.Success)
        {
            return false;
        }

        var openBraceIndex = match.Index + match.Length - 1;
        var closeBraceIndex = FindMatchingBrace(query, openBraceIndex);
        if (closeBraceIndex < 0)
        {
            return false;
        }

        body = query.Substring(openBraceIndex + 1, closeBraceIndex - openBraceIndex - 1);
        return true;
    }

    private static int FindMatchingBrace(string text, int openIndex)
    {
        var depth = 0;
        for (var i = openIndex; i < text.Length; i++)
        {
            if (text[i] == '{')
            {
                depth++;
            }
            else if (text[i] == '}')
            {
                depth--;
                if (depth == 0)
                {
                    return i;
                }
            }
        }
        return -1;
    }

    private static bool TryParseSelectionSet(
        string body,
        out List<FieldSelection> selections,
        out string? error)
    {
        selections = [];
        error = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var i = 0;

        while (i < body.Length)
        {
            while (i < body.Length && (char.IsWhiteSpace(body[i]) || body[i] == ','))
            {
                i++;
            }

            if (i >= body.Length)
            {
                break;
            }

            var nameStart = i;
            while (i < body.Length && (char.IsLetterOrDigit(body[i]) || body[i] == '_'))
            {
                i++;
            }

            if (i == nameStart)
            {
                error = $"Cu phap truy van khong hop le gan ky tu '{body[i]}'.";
                return false;
            }

            var fieldName = body.Substring(nameStart, i - nameStart);

            while (i < body.Length && char.IsWhiteSpace(body[i]))
            {
                i++;
            }

            List<string>? subFields = null;
            if (i < body.Length && body[i] == '{')
            {
                var closeIdx = FindMatchingBrace(body, i);
                if (closeIdx < 0)
                {
                    error = $"Thieu dau '}}' dong cho truong '{fieldName}'.";
                    return false;
                }

                var inner = body.Substring(i + 1, closeIdx - i - 1);
                if (inner.Contains('{') || inner.Contains('}'))
                {
                    error = $"Truong '{fieldName}' khong ho tro long sau hon nua.";
                    return false;
                }

                subFields = Regex.Split(inner, @"[\s,]+")
                    .Where(s => !string.IsNullOrWhiteSpace(s))
                    .Distinct(StringComparer.Ordinal)
                    .ToList();

                if (subFields.Count == 0)
                {
                    error = $"Truong '{fieldName}' can chon it nhat mot truong con.";
                    return false;
                }

                i = closeIdx + 1;
            }

            if (seen.Add(fieldName))
            {
                selections.Add(new FieldSelection(fieldName, subFields));
            }
        }

        return true;
    }

    private static string? ValidateSelections(List<FieldSelection> selections)
    {
        var unsupported = new List<string>();

        foreach (var item in selections)
        {
            if (item.Name == "passenger")
            {
                if (item.SubFields is null)
                {
                    return "Truong 'passenger' can chon truong con, vi du: passenger { id fullName }.";
                }

                var badSub = item.SubFields
                    .Where(f => !SupportedPassengerFields.Contains(f))
                    .ToArray();
                if (badSub.Length > 0)
                {
                    return $"Truong con khong ho tro trong passenger: {string.Join(", ", badSub)}. " +
                           $"Ho tro: {string.Join(", ", SupportedPassengerFields)}";
                }
                continue;
            }

            if (item.Name == "driver")
            {
                if (item.SubFields is null)
                {
                    return "Truong 'driver' can chon truong con, vi du: driver { id fullName licensePlate }.";
                }

                var badSub = item.SubFields
                    .Where(f => !SupportedDriverFields.Contains(f))
                    .ToArray();
                if (badSub.Length > 0)
                {
                    return $"Truong con khong ho tro trong driver: {string.Join(", ", badSub)}. " +
                           $"Ho tro: {string.Join(", ", SupportedDriverFields)}";
                }
                continue;
            }

            if (item.SubFields is not null)
            {
                return $"Truong '{item.Name}' la kieu vo huong, khong co truong con.";
            }

            if (!SupportedTripScalarFields.Contains(item.Name))
            {
                unsupported.Add(item.Name);
            }
        }

        if (unsupported.Count > 0)
        {
            var allSupported = SupportedTripScalarFields.Concat(["passenger", "driver"]);
            return $"Truong khong ho tro: {string.Join(", ", unsupported)}. " +
                   $"Cac truong ho tro: {string.Join(", ", allSupported)}";
        }

        return null;
    }

    private static Dictionary<string, object?> ShapeTrip(
        TripDto trip,
        List<FieldSelection> selections,
        Dictionary<string, PassengerDto> passengers,
        Dictionary<string, DriverDto> drivers)
    {
        var shaped = new Dictionary<string, object?>();
        foreach (var item in selections)
        {
            shaped[item.Name] = item.Name switch
            {
                "id" => trip.Id,
                "userId" => trip.UserId,
                "driverId" => trip.DriverId,
                "pickupLocation" => trip.PickupLocation,
                "dropoffLocation" => trip.DropoffLocation,
                "status" => trip.Status,
                "createdAt" => trip.CreatedAt,
                "updatedAt" => trip.UpdatedAt,
                "passenger" => passengers.TryGetValue(trip.UserId, out var p)
                    ? ShapePassenger(p, item.SubFields!)
                    : null,
                "driver" => trip.DriverId is not null && drivers.TryGetValue(trip.DriverId, out var d)
                    ? ShapeDriver(d, item.SubFields!)
                    : null,
                _ => null
            };
        }
        return shaped;
    }

    private static Dictionary<string, object?> ShapePassenger(
        PassengerDto passenger,
        List<string> fields)
    {
        var shaped = new Dictionary<string, object?>();
        foreach (var field in fields)
        {
            shaped[field] = field switch
            {
                "id" => passenger.Id,
                "fullName" => passenger.FullName,
                _ => null
            };
        }
        return shaped;
    }

    private static Dictionary<string, object?> ShapeDriver(
        DriverDto driver,
        List<string> fields)
    {
        var shaped = new Dictionary<string, object?>();
        foreach (var field in fields)
        {
            shaped[field] = field switch
            {
                "id" => driver.Id,
                "fullName" => driver.FullName,
                "licensePlate" => driver.LicensePlate,
                "isAvailable" => driver.IsAvailable,
                _ => null
            };
        }
        return shaped;
    }

    private sealed record FieldSelection(string Name, List<string>? SubFields);
}

record GraphqlRequest(string Query);

sealed record GraphqlResponse(
    Dictionary<string, object?>? Data,
    string[]? Errors)
{
    public bool HasErrors => Errors is { Length: > 0 };

    public static GraphqlResponse FromData(Dictionary<string, object?> data)
        => new(data, null);

    public static GraphqlResponse FromError(string message)
        => new(null, [message]);
}
