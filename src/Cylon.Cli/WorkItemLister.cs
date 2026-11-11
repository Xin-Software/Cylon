using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Cylon.Cli;

internal static class WorkItemLister
{
    internal static bool IsValidStatus(string status) =>
        status is "backlog" or "ready" or "inProgress" or "blocked"
            or "awaitingReview" or "rejected" or "done" or "cancelled";

    internal static async Task<string> ListAsync(HttpClient client, string address, string? status)
    {
        var output = new StringBuilder();
        var page = 1;
        int totalPages;
        do
        {
            var path = $"/api/work-items?page={page}&pageSize=25";
            if (status is not null)
                path += $"&status={Uri.EscapeDataString(status)}";

            using var response = await client.GetAsync(new Uri(new Uri(address), path));
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync();
                throw new HttpRequestException(
                    $"Work item API returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}): {body}");
            }

            var result = await response.Content.ReadFromJsonAsync<WorkItemPage>();
            if (result is null || result.Page != page || result.TotalPages < 0 || result.Items is null)
                throw new JsonException("The work item API returned an invalid page.");

            foreach (var item in result.Items)
            {
                if (item is null || item.Id == Guid.Empty || item.Title is null || item.Status is null)
                    throw new JsonException("The work item API returned an invalid work item.");

                if (output.Length == 0)
                    output.AppendLine("ID\tTITLE\tSTATUS");
                output.AppendLine($"{item.Id}\t{JsonSerializer.Serialize(item.Title)}\t{item.Status}");
            }

            totalPages = result.TotalPages;
            page++;
        } while (page <= totalPages);

        return output.Length == 0 ? $"No work items found.{Environment.NewLine}" : output.ToString();
    }

    private sealed class WorkItemPage
    {
        public required int Page { get; init; }
        public required int TotalPages { get; init; }
        public required WorkItem[] Items { get; init; }
    }

    private sealed class WorkItem
    {
        public required Guid Id { get; init; }
        public required string Title { get; init; }
        public required string Status { get; init; }
    }
}
