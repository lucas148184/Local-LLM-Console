# 模拟 Ollama SSE 流式端点，用于本机离线时验证 ChatStreamAsync 是否逐字回调
$prefix = 'http://127.0.0.1:11434/'
$listener = New-Object System.Net.HttpListener
$listener.Prefixes.Add($prefix)
try {
    $listener.Start()
    Write-Host "Mock Ollama listening on $prefix"
} catch {
    Write-Host "Failed to start listener: $($_.Exception.Message)"
    exit 1
}

while ($listener.IsListening) {
    try {
        $context = $listener.GetContext()
    } catch { break }
    $req = $context.Request
    $res = $context.Response
    $path = $req.Url.LocalPath
    Write-Host "$($req.HttpMethod) $path"

    if ($path -eq '/api/tags' -and $req.HttpMethod -eq 'GET') {
        $json = '{"models":[{"name":"test-model","modified_at":"2024-01-01T00:00:00Z"}]}'
        $buf = [System.Text.Encoding]::UTF8.GetBytes($json)
        $res.ContentType = 'application/json'
        $res.ContentLength64 = $buf.Length
        $res.OutputStream.Write($buf, 0, $buf.Length)
        $res.Close()
        continue
    }

    if ($path -eq '/api/chat' -and $req.HttpMethod -eq 'POST') {
        # drain body
        $reader = New-Object System.IO.StreamReader($req.InputStream)
        [void]$reader.ReadToEnd()
        $reader.Dispose()

        $res.StatusCode = 200
        $res.ContentType = 'application/x-ndjson'
        $res.Headers.Add('Cache-Control', 'no-cache')
        $output = $res.OutputStream
        $writer = New-Object System.IO.StreamWriter($output, [System.Text.Encoding]::UTF8)

        $msg = '你好，这是测试逐字流式输出效果，每个字都会单独一行NDJSON返回。'
        for ($i = 0; $i -lt $msg.Length; $i++) {
            $piece = $msg[$i].ToString()
            # escape for JSON
            $piece = $piece -replace '\\', '\\' -replace '"', '\\"' -replace '\n', '\\n'
            $json = "{`"model`":`"test-model`",`"message`":{`"role`":`"assistant`",`"content`":`"$piece`"},`"done`":false}"
            $writer.WriteLine($json)
            $writer.Flush()
            Start-Sleep -Milliseconds 80
        }
        $writer.WriteLine("{`"model`":`"test-model`",`"message`":{`"role`":`"assistant`",`"content`":`"`"},`"done`":true}")
        $writer.Flush()
        $writer.Close()
        continue
    }

    $res.StatusCode = 404
    $res.Close()
}
$listener.Stop()
