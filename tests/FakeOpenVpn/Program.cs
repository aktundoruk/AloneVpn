using System.Net;
using System.Net.Sockets;
using System.Text;

// A stand-in for OpenVPN, for the tests of how the service treats an OpenVPN
// that connects, never connects, or goes away (TunnelEngineTests). It is a
// process of its own because that is what the service starts and, when it
// must, kills. It speaks just enough of the management interface:
//
//   FakeOpenVpn --management 127.0.0.1 <port> <password file> --plan <folder>
//
// <folder>/plan.txt holds one line per start, the last one repeating:
//   up                 report the tunnel as up after "hold release", then stay
//   up exit=<ms>:<n>   the same, then end with exit code n after ms
//   never              answer commands but never report the tunnel as up
//   authfail           report a rejected password (">PASSWORD:Verification Failed") and end
//   authfail-state     the same, said the other way (state EXITING, auth-failure)
//   silent             never open the management port
// Each start adds its process id as a line to <folder>/runs.txt.

string? port = null, passwordFile = null, plan = null;
for (var i = 0; i < args.Length; i++)
{
    if (args[i] == "--management" && i + 3 < args.Length)
    {
        port = args[i + 2];
        passwordFile = args[i + 3];
    }
    else if (args[i] == "--plan" && i + 1 < args.Length)
    {
        plan = args[i + 1];
    }
}

if (port is null || passwordFile is null || plan is null)
{
    Console.Error.WriteLine("usage: FakeOpenVpn --management 127.0.0.1 <port> <password file> --plan <folder>");
    return 2;
}

var runsPath = Path.Combine(plan, "runs.txt");
var run = File.Exists(runsPath) ? File.ReadAllLines(runsPath).Length : 0;
File.AppendAllText(runsPath, Environment.ProcessId + "\n");
var lines = File.ReadAllLines(Path.Combine(plan, "plan.txt")).Where(l => l.Trim().Length > 0).ToArray();
var words = lines[Math.Min(run, lines.Length - 1)].Split(' ', StringSplitOptions.RemoveEmptyEntries);
var behaviour = words[0];

if (behaviour == "silent")
{
    Thread.Sleep(Timeout.Infinite);
    return 0;
}

var password = File.ReadAllLines(passwordFile)[0];
using var listener = new TcpListener(IPAddress.Loopback, int.Parse(port));
listener.Start();
using var client = listener.AcceptTcpClient();
using var stream = client.GetStream();
using var reader = new StreamReader(stream, Encoding.UTF8);

void Send(string text) => stream.Write(Encoding.UTF8.GetBytes(text));

Send("ENTER PASSWORD:");
if (reader.ReadLine() != password)
{
    Send("ERROR: bad password\r\n");
    return 3;
}

Send("SUCCESS: password is correct\r\n");
Send(">INFO:OpenVPN Management Interface Version 5 -- type 'help' for more info\r\n");
Send(">HOLD:Waiting for hold release:0\r\n");

while (reader.ReadLine() is { } command)
{
    switch (command)
    {
        case "state on":
            Send("SUCCESS: real-time state notification set to ON\r\n");
            break;

        case "hold release":
            Send("SUCCESS: hold release succeeded\r\n");
            switch (behaviour)
            {
                case "up":
                    Send(">STATE:1700000000,CONNECTED,SUCCESS,10.8.0.2,203.0.113.1,1194,,\r\n");
                    if (words.FirstOrDefault(w => w.StartsWith("exit=", StringComparison.Ordinal)) is { } exit)
                    {
                        var parts = exit[5..].Split(':');
                        Thread.Sleep(int.Parse(parts[0]));
                        return int.Parse(parts[1]);
                    }

                    break;

                // OpenVPN says a rejected password in two ways; either alone must be enough.
                case "authfail":
                    Send(">PASSWORD:Verification Failed: 'Auth'\r\n");
                    return 1;

                case "authfail-state":
                    Send(">STATE:1700000000,EXITING,auth-failure,,,,,\r\n");
                    return 1;
            }

            break;

        case "signal SIGTERM":
            Send("SUCCESS: signal SIGTERM thrown\r\n");
            Send(">STATE:1700000000,EXITING,SIGTERM,,,,,\r\n");
            return 0;

        default:
            Send("ERROR: unknown command\r\n");
            break;
    }
}

return 0;
