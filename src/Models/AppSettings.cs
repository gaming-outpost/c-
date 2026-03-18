using System.Text.Json.Serialization;

namespace CoastalCommandCenter.Models;

public class AppSettings
{
    [JsonPropertyName("selectedLiveFeedIds")]
    public List<string> SelectedLiveFeedIds { get; set; } = [];
}
