# 打包内嵌 FFmpeg 引擎资源
#
# 把 ffmpeg.exe 与 ffprobe.exe 合并成单一二进制并做 LZMA2(xz) 压缩，输出
# src/VideoSubtitleStudio/Resources/engine.bin.xz，供单文件 exe 内嵌使用。
#
# 布局（与 Services/EmbeddedRuntime.cs 一一对应）：
#   XZ( [u32 大端 ffmpeg 长度][ffmpeg.exe 字节] [u32 大端 ffprobe 长度][ffprobe.exe 字节] )
#
# 用法：
#   pwsh -File tools/pack-engine.ps1                                   # 用默认路径
#   pwsh -File tools/pack-engine.ps1 -FFmpeg D:\ff\ffmpeg.exe -FFprobe D:\ff\ffprobe.exe
#
# 依赖：7-Zip（默认 C:\Program Files\7-Zip\7z.exe，可用 -SevenZip 指定）。

param(
    [string]$FFmpeg = 'C:\dev\ffmpeg\bin\ffmpeg.exe',
    [string]$FFprobe = 'C:\dev\ffmpeg\bin\ffprobe.exe',
    [string]$Out = (Join-Path $PSScriptRoot '..\src\VideoSubtitleStudio\Resources\engine.bin.xz'),
    [string]$SevenZip = 'C:\Program Files\7-Zip\7z.exe'
)

$ErrorActionPreference = 'Stop'

foreach ($p in @($FFmpeg, $FFprobe)) {
    if (-not (Test-Path -LiteralPath $p)) { throw "找不到可执行文件：$p" }
}
if (-not (Test-Path -LiteralPath $SevenZip)) { throw "找不到 7-Zip：$SevenZip" }

$Out = [IO.Path]::GetFullPath($Out)
$work = Join-Path ([IO.Path]::GetTempPath()) ("vss-pack-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null

try {
    $bin = Join-Path $work 'engine.bin'
    $fs = [IO.File]::Create($bin)
    try {
        foreach ($file in @($FFmpeg, $FFprobe)) {
            $bytes = [IO.File]::ReadAllBytes($file)
            $len = [int]$bytes.Length
            $header = [byte[]]@(
                [byte](($len -shr 24) -band 0xFF),
                [byte](($len -shr 16) -band 0xFF),
                [byte](($len -shr 8) -band 0xFF),
                [byte]($len -band 0xFF)
            )
            $fs.Write($header, 0, 4)
            $fs.Write($bytes, 0, $bytes.Length)
            Write-Host ("加入 {0}（{1:N1} MB）" -f (Split-Path $file -Leaf), ($bytes.Length / 1MB))
        }
    }
    finally { $fs.Dispose() }

    # xz 压缩（7-Zip 的 xz 编码器即 LZMA2）
    & $SevenZip a -tXZ -mx=9 "-o$Out" $bin | Out-Null
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $Out)) { throw "7-Zip 压缩失败（exit=$LASTEXITCODE）" }

    # 回读校验：解压后必须与原 engine.bin 完全一致
    $verify = Join-Path $work 'verify'
    New-Item -ItemType Directory -Path $verify | Out-Null
    & $SevenZip x -y "-o$verify" $Out | Out-Null
    $unpacked = Join-Path $verify 'engine.bin'
    $a = (Get-FileHash -LiteralPath $unpacked -Algorithm SHA256).Hash
    $b = (Get-FileHash -LiteralPath $bin -Algorithm SHA256).Hash
    if ($a -ne $b) { throw '回读校验失败：解压结果与原始 engine.bin 不一致' }

    $size = (Get-Item -LiteralPath $Out).Length
    Write-Host ("输出 {0}（{1:N1} MB，压缩率 {2:P0}）" -f $Out, ($size / 1MB), ($size / ([IO.File]::ReadAllBytes($bin).Length)))
    Write-Host "回读校验通过"
}
finally {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}
