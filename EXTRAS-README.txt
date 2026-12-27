================================================================================
EXTRAS-README: CodeBrix.VideoPlayback.Streaming
Samples, tools and other content in this repository that is not part of a NuGet
package
================================================================================

This repository ships no sample applications, demos or command-line tools.
Exactly one project is packable - src/CodeBrix.VideoPlayback.Streaming - and
everything else listed below exists only to test or document it. None of it is
included in the CodeBrix.VideoPlayback.Streaming.MitLicenseForever package.

For runnable, compilable usage of the library, read the test project: the
"WORKING EXAMPLES ON GITHUB" section of AGENT-README.txt maps each feature area
to the test file that exercises it.


TEST PROJECT
============
    tests/CodeBrix.VideoPlayback.Streaming.Tests/

The only non-package project in the solution. xUnit v3; run it as described in
MAINTAINER-README.txt (TESTING).

Its Support folder holds things that may be of use elsewhere: a sender that
encodes pictures and sound in real time (Broadcast.cs), a viewer that remembers
what it saw (Viewer.cs), and a sound engine without a device (SilentEngine.cs).
