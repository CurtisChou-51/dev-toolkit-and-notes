<Query Kind="Program">
  <Namespace>System.Net.Http</Namespace>
</Query>

async void Main()
{
    var url = "https://example.com/";
    var client = new HttpClient();
    
    // 內部緩衝的欄位，.NET Framework 為 bufferedContent，新版為 _bufferedContent
    var field = typeof(HttpContent)
        .GetFields(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
        .FirstOrDefault(f => f.Name.TrimStart('_') == "bufferedContent");
    
    foreach (var option in new[] { HttpCompletionOption.ResponseContentRead, HttpCompletionOption.ResponseHeadersRead })
    {
        using (var response = await client.GetAsync(url, option))
        {
            response.EnsureSuccessStatusCode();
            var buffer = field?.GetValue(response.Content);
    
            // await response.Content.ReadAsStringAsync();  // 取消註解後，ResponseHeadersRead 的 CanSeek 也會變成 True
    
            using (var source = await response.Content.ReadAsStreamAsync())
            {
                new
                {
                    Option = option.ToString(),
                    Buffer = buffer?.GetType().FullName ?? "null",
                    Source = source.GetType().FullName,
                    source.CanSeek,
                    Length = source.CanSeek ? source.Length : (long?)null,  // 網路串流取 Length 會拋例外
                    response.Content.Headers.ContentLength
                }.Dump();
            }
        }
    }
    
    client.Dispose();
}
