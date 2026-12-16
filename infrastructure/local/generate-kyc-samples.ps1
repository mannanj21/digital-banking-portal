$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$root = Resolve-Path (Join-Path $PSScriptRoot '../..')
$public = Join-Path $root 'frontend/public/demo-documents'
$acceptance = Join-Path $root 'backend/src/Banking.Api/DemoAcceptance'
New-Item -ItemType Directory -Force $public, $acceptance | Out-Null

$bitmap = New-Object System.Drawing.Bitmap 480, 320
$graphics = [System.Drawing.Graphics]::FromImage($bitmap)
$title = New-Object System.Drawing.Font 'Arial', 26, ([System.Drawing.FontStyle]::Bold)
$body = New-Object System.Drawing.Font 'Arial', 14
try {
    $graphics.Clear([System.Drawing.Color]::Honeydew)
    $graphics.DrawRectangle([System.Drawing.Pens]::DarkSlateGray, 12, 12, 455, 295)
    $graphics.DrawString('FICTIONAL SAMPLE', $title, [System.Drawing.Brushes]::DarkSlateGray, 32, 42)
    $graphics.DrawString('Synthetic photo placeholder', $body, [System.Drawing.Brushes]::DarkSlateGray, 32, 105)
    $graphics.DrawString('Digital Banking Portal demonstration', $body, [System.Drawing.Brushes]::DarkSlateGray, 32, 248)
    $bitmap.Save((Join-Path $public 'fictional-photo.png'), [System.Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Save((Join-Path $public 'fictional-photo.jpg'), [System.Drawing.Imaging.ImageFormat]::Jpeg)
} finally {
    $title.Dispose()
    $body.Dispose()
    $graphics.Dispose()
    $bitmap.Dispose()
}

function Write-SamplePdf($path, $catalogSuffix) {
    $ascii = [System.Text.Encoding]::ASCII
    $body = 'BT /F1 24 Tf 52 700 Td (FICTIONAL DEMO DOCUMENT) Tj 0 -42 Td /F1 12 Tf (Synthetic KYC sample. Valid only in the banking portal demo.) Tj ET'
    $objects = @(
        "<< /Type /Catalog /Pages 2 0 R $catalogSuffix >>",
        '<< /Type /Pages /Kids [3 0 R] /Count 1 >>',
        '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>',
        '<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>',
        "<< /Length $($body.Length) >>`nstream`n$body`nendstream"
    )
    $pdf = "%PDF-1.4`n"
    $offsets = @()
    for ($i = 0; $i -lt $objects.Length; $i++) {
        $offsets += $ascii.GetByteCount($pdf)
        $pdf += "$($i + 1) 0 obj`n$($objects[$i])`nendobj`n"
    }
    $xref = $ascii.GetByteCount($pdf)
    $pdf += "xref`n0 6`n0000000000 65535 f `n"
    foreach ($offset in $offsets) { $pdf += ('{0:D10} 00000 n ' -f $offset) + "`n" }
    $pdf += "trailer`n<< /Root 1 0 R /Size 6 >>`nstartxref`n$xref`n%%EOF`n"
    [System.IO.File]::WriteAllText($path, $pdf, $ascii)
}

Write-SamplePdf (Join-Path $public 'fictional-proof.pdf') ''
Write-SamplePdf (Join-Path $acceptance 'active-policy.pdf') '/OpenAction << /S /JavaScript /JS () >>'
[System.IO.File]::WriteAllText((Join-Path $acceptance 'wrong-type.pdf'), 'Synthetic type mismatch fixture.', [System.Text.Encoding]::ASCII)
