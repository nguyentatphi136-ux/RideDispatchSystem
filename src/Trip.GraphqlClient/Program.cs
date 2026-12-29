using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

var apiBaseUrl = (args.Length > 0
    ? args[0]
    : Environment.GetEnvironmentVariable("TRIP_API_URL") ?? "http://localhost:5050").TrimEnd('/');

using var http = new HttpClient
{
    BaseAddress = new Uri(apiBaseUrl)
};

// 1. Truy vấn rút gọn cho màn hình danh sách trên di động (giảm over-fetching)
var compactQuery = """
query {
  trips {
    id
    pickupLocation
    dropoffLocation
    status
  }
}
""";

// 2. Truy vấn tổng hợp cho bảng điều phối (giảm under-fetching bằng quan hệ lồng)
var dashboardQuery = """
query {
  trips {
    id
    status
    createdAt
    passenger {
      id
      fullName
    }
    driver {
      fullName
      licensePlate
    }
  }
}
""";

// 3. Truy vấn lỗi với trường không tồn tại trong lược đồ (kiểm tra hợp đồng dữ liệu)
var invalidQuery = """
query {
  trips {
    id
    fare
  }
}
""";

await SendGraphqlQueryAsync(http, "1. Truy van gon cho man hinh hanh khach", compactQuery);
await SendGraphqlQueryAsync(http, "2. Truy van bang dieu phoi (long passenger & driver)", dashboardQuery);
await SendGraphqlQueryAsync(http, "3. Truy van loi - truong khong ho tro", invalidQuery);
await CompareRestVsGraphqlPayloadAsync(http);

static async Task SendGraphqlQueryAsync(HttpClient http, string title, string query)
{
    Console.WriteLine();
    Console.WriteLine(title);
    Console.WriteLine(new string('-', title.Length));
    Console.WriteLine(query);

    try
    {
        var response = await http.PostAsJsonAsync("/graphql", new GraphqlRequest(query));
        var body = await response.Content.ReadFromJsonAsync<GraphqlResponse>();

        if (!response.IsSuccessStatusCode)
        {
            Console.WriteLine($"Loi {(int)response.StatusCode}: {string.Join(", ", body?.Errors ?? [])}");
            return;
        }

        var formattedJson = JsonSerializer.Serialize(
            body?.Data,
            new JsonSerializerOptions { WriteIndented = true });
        Console.WriteLine(formattedJson);
    }
    catch (HttpRequestException ex)
    {
        Console.WriteLine($"Loi ket noi HTTP: {ex.Message}");
    }
    catch (JsonException ex)
    {
        Console.WriteLine($"Loi doc JSON: {ex.Message}");
    }
}

static async Task CompareRestVsGraphqlPayloadAsync(HttpClient http)
{
    const string title = "4. So sanh kich thuoc phan hoi REST vs GraphQL";
    Console.WriteLine();
    Console.WriteLine(title);
    Console.WriteLine(new string('-', title.Length));

    try
    {
        var restJson = await http.GetStringAsync("/users/U001/trips");
        var graphqlResp = await http.PostAsJsonAsync(
            "/graphql",
            new GraphqlRequest("query { trips { id status } }"));
        var graphqlJson = await graphqlResp.Content.ReadAsStringAsync();

        Console.WriteLine($"REST GET /users/U001/trips : {Encoding.UTF8.GetByteCount(restJson)} bytes");
        Console.WriteLine($"GraphQL POST /graphql (id, status) : {Encoding.UTF8.GetByteCount(graphqlJson)} bytes");
    }
    catch (HttpRequestException ex)
    {
        Console.WriteLine($"Loi ket noi HTTP khi so sanh: {ex.Message}");
    }
}

record GraphqlRequest(string Query);
record GraphqlResponse(JsonElement? Data, string[]? Errors);
