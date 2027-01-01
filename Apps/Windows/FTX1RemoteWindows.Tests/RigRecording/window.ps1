# Works the window of the app with the given process id, for WindowsHubModeRun: one
# command per line on stdin, one line back for each. Never touches the mouse or keyboard.
param([int]$AppId)
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
Add-Type -ReferencedAssemblies System.Drawing @'
using System; using System.Drawing; using System.Runtime.InteropServices;
public static class Shot {
  [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr w, IntPtr dc, uint flags);
  [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr w, out R r);
  struct R { public int L, T, Rt, B; }
  public static void Save(IntPtr w, string path) {
    R r; GetWindowRect(w, out r);
    using (var b = new Bitmap(r.Rt - r.L, r.B - r.T)) {
      using (var g = Graphics.FromImage(b)) { var dc = g.GetHdc(); PrintWindow(w, dc, 2); g.ReleaseHdc(dc); }
      b.Save(path);
    }
  }
}
'@
$A = [System.Windows.Automation.AutomationElement]
$descendants = [System.Windows.Automation.TreeScope]::Descendants
function Windows() {
  $mine = New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty, $AppId)
  $A::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, $mine) | Where-Object { $_.Current.Name -and (-not $script:title -or $_.Current.Name -eq $script:title) }
}
function Find($id) {
  $byId = New-Object System.Windows.Automation.PropertyCondition($A::AutomationIdProperty, $id)
  $byName = New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, $id)
  # A window being drawn again can be without it for a moment.
  for ($i = 0; $i -lt 20; $i++) {
    foreach ($w in Windows) {
      foreach ($c in $byId, $byName) { $e = $w.FindFirst($descendants, $c); if ($e) { return $e } }
    }
    Start-Sleep -Milliseconds 100
  }
  throw "nothing called $id in $((Windows | ForEach-Object { $_.Current.Name }) -join ';')"
}
while ($null -ne ($line = [Console]::In.ReadLine())) {
  $verb, $what, $title = $line -split '\|'   # the window's title, or any window
  try {
    switch ($verb) {
      'text' { $e = Find $what; $answer = "$($e.Current.Name)" }
      'enabled' { $answer = "$((Find $what).Current.IsEnabled)" }
      'invoke' {
        # A label stands for the button it is on.
        $e = Find $what; $pattern = $null
        while ($e -and -not $e.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$pattern)) {
          $e = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($e)
        }
        $pattern.Invoke(); $answer = 'ok'
      }
      'select' {
        $e = Find $what; $pattern = $null
        while ($e -and -not $e.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$pattern)) {
          $e = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($e)
        }
        $pattern.Select(); $answer = 'ok'
      }
      'toggle' { (Find $what).GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle(); $answer = 'ok' }
      'state' { $answer = "$((Find $what).GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState)" }
      # The window the named thing is in, to the file given as the title.
      'shotof' {
        $file = $title; $title = ''; $e = Find $what
        while ($e.Current.ControlType -ne [System.Windows.Automation.ControlType]::Window -or -not $e.Current.NativeWindowHandle) {
          $e = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($e)
        }
        [Shot]::Save([IntPtr]$e.Current.NativeWindowHandle, $file); $answer = 'ok'
      }
      'shot' { [Shot]::Save([IntPtr](@(Windows)[0].Current.NativeWindowHandle), $what); $answer = 'ok' }
      'windows' { $answer = (Windows | ForEach-Object { $_.Current.Name }) -join ';' }
      'close' { @(Windows)[0].GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close(); $answer = 'ok' }
      # Any text in the window that has this in it.
      'has' {
        $all = Windows | ForEach-Object { $_.FindAll($descendants, [System.Windows.Automation.Condition]::TrueCondition) } | ForEach-Object { $_.Current.Name }
        $answer = "$([bool]($all | Where-Object { $_ -like "*$what*" }))"
      }
    }
  } catch { $answer = "error: $($_.Exception.Message)" }
  [Console]::Out.WriteLine(($answer -replace '[\r\n]+', ' '))
}
