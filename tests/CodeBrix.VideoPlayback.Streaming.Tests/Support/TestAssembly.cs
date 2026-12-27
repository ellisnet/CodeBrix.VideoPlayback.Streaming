using Xunit.Sdk;
using Xunit.v3;

// The end-to-end tests play in real time. Running them side by side would only measure how busy the computer is.
[assembly: Parallelization(Mode = ParallelMode.None)]
