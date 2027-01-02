using System;
using System.Collections.Generic;
using System.Text.Json;

namespace IinaWindows.Mpv
{
    /// <summary>Une sortie audio de Windows : son nom pour mpv (« wasapi/{…} »), et celui que Windows affiche.</summary>
    public sealed record AudioOutput(string Id, string Name)
    {
        /// <summary>Les sorties branchées, d'après la propriété audio-device-list de mpv, en JSON.</summary>
        public static List<AudioOutput> Parse(string deviceList)
        {
            var outputs = new List<AudioOutput>();
            if (string.IsNullOrEmpty(deviceList)) return outputs;
            using var json = JsonDocument.Parse(deviceList);
            if (json.RootElement.ValueKind != JsonValueKind.Array) return outputs;
            foreach (var device in json.RootElement.EnumerateArray())
            {
                string id = device.GetProperty("name").GetString();
                // mpv en propose d'autres, qui passent par des chemins moins directs vers les mêmes cartes.
                if (id.StartsWith("wasapi/", StringComparison.Ordinal)) outputs.Add(new AudioOutput(id, device.GetProperty("description").GetString()));
            }
            return outputs;
        }
    }
}
