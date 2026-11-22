[CmdletBinding()]
param(
	[string]$AsOfDate = "2026-11-19",
	[string]$OutputDirectory = "data\public-corpus"
)

$ErrorActionPreference = "Stop"
$parts = @(
	"1", "3", "9", "10", "11", "12", "13", "14", "15", "16", "21", "22", "25", "28", "31", "32", "34", "41", "43", "44", "45", "47", "48", "50", "51", "52", "53", "151", "155", "157", "160", "162", "168", "201", "202", "204", "205", "206", "207", "208", "210", "211", "213", "215", "217", "219", "222", "223", "225", "226", "228"
)

$destination = Join-Path $PSScriptRoot "..\$OutputDirectory"
New-Item -ItemType Directory -Path $destination -Force | Out-Null

foreach ($part in $parts) {
	$path = Join-Path $destination "title-12-part-$part.xml"
	$uri = "https://www.ecfr.gov/api/versioner/v1/full/$AsOfDate/title-12.xml?part=$part"
	$status = & curl.exe --noproxy "*" --compressed -sS -H "Accept-Encoding: gzip, deflate" -o $path -w "%{http_code}" --max-time 60 $uri
	if ($LASTEXITCODE -ne 0 -or $status -ne "200") {
		Remove-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue
		throw "eCFR download failed for Title 12 Part $part (HTTP $status). Verify the as-of date and network access."
	}

	$xml = [System.Xml.XmlDocument]::new()
	$xml.Load($path)
	if ($xml.DocumentElement.GetAttribute("TYPE") -ne "PART") {
		Remove-Item -LiteralPath $path -Force
		throw "The eCFR response for Title 12 Part $part did not contain a part document."
	}
	Write-Host "Downloaded 12 CFR Part $part"
}

Write-Host "Downloaded $($parts.Count) official U.S. federal regulatory documents to $destination (as of $AsOfDate)."
