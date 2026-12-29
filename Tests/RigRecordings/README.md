# Rig recordings

What the Windows app sends to the radio, recorded from the real app before
its polling and commands move into `RigSession` (docs/linux-port.md), which
has to do the same. Written by `RigRecorder` in
`Apps/Windows/FTX1RemoteWindows.Tests/RigRecording/`; don't edit them.

One file per scenario (`RigScenarios.cs`), in order:

- `connect`, `hub client connects`: what each sends.
- `> …`: a hub command, `@panel …` = something done at the radio,
  `@close window`, `@drop link`; below it, what the app sent.
- `poll A:`: a poll written out; `poll A` alone is the same one again.
- `while scanning`: the short poll repeated during a memory scan, once.
- `= name value`: a field that changed in the state pushed to hub clients.

The radio is `FakeRig`, on loopback addresses: no recording involves a real
one. Not covered, as no hub command does them: the window's own buttons
(PTT, TUNE, quick split, Disconnect), Local mode, and the CW, RTTY/PSK, APRS
and FreeDV senders.

On Windows, with FTX1 Remote closed and a Debug build of it, about a minute
(ten app windows open and close by themselves):

    $env:FTX1_RECORD_APP = "<repo>\Apps\Windows\FTX1RemoteWindows\bin\Debug\net10.0-windows10.0.19041.0\win-x64\FTX1RemoteWindows.exe"
    $env:FTX1_RECORD_CHECK = "1"   # compare; leave out to record again
    dotnet test --filter RigRecorder

The same check on the hub with no window (Core's `HubRunner`), on
any system; it only ever compares:

    FTX1_RECORD_APP=headless dotnet test --filter RigRecorder

And on the Pi's program itself (Linux, after `dotnet build` in `Apps/FTX1Remote.Hub`):

    FTX1_RECORD_APP=<repo>/Apps/FTX1Remote.Hub/bin/Debug/net10.0/ftx1-hub dotnet test --filter RigRecorder

Recording again is right only after a deliberate change to what the app
sends; look through the diff.
