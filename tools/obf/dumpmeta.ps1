# 把 Assembly-CSharp.dll 的类型 / 方法 / 字段 / 属性名导出成 TSV，给 checkrefl.py 用。
param([string]$Dll, [string]$Out)
Add-Type -AssemblyName System.Reflection.Metadata
$fs = [IO.File]::OpenRead($Dll)
$pe = [System.Reflection.PortableExecutable.PEReader]::new($fs)
$md = [System.Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
$sb = [Text.StringBuilder]::new()
foreach ($th in $md.TypeDefinitions) {
  $t = $md.GetTypeDefinition($th); $tn = $md.GetString($t.Name)
  [void]$sb.Append("type`t$tn`t$tn`t$($t.GetMethods().Count)`n")
  foreach ($h in $t.GetMethods()) { $m = $md.GetMethodDefinition($h); [void]$sb.Append("method`t$tn`t$($md.GetString($m.Name))`t$($m.GetParameters().Count)|$($m.Attributes)`n") }
  foreach ($h in $t.GetFields()) { $f = $md.GetFieldDefinition($h); [void]$sb.Append("field`t$tn`t$($md.GetString($f.Name))`t$($f.Attributes)`n") }
  foreach ($h in $t.GetProperties()) { $p = $md.GetPropertyDefinition($h); [void]$sb.Append("prop`t$tn`t$($md.GetString($p.Name))`t`n") }
}
[IO.File]::WriteAllText($Out, $sb.ToString(), [Text.UTF8Encoding]::new($false))
$pe.Dispose(); $fs.Dispose()
