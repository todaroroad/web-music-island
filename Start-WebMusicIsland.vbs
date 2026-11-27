Set fso = CreateObject("Scripting.FileSystemObject")
Set sh = CreateObject("WScript.Shell")
rootDir = fso.GetParentFolderName(WScript.ScriptFullName)
portableExe = rootDir & "\WebMusicIsland.exe"
binExe = rootDir & "\bin\WebMusicIsland.exe"
If fso.FileExists(portableExe) Then
    sh.Run """" & portableExe & """", 1, False
ElseIf fso.FileExists(binExe) Then
    sh.Run """" & binExe & """", 1, False
End If
