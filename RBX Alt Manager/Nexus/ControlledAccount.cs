using Newtonsoft.Json;
using RBX_Alt_Manager.Classes;
using RBX_Alt_Manager.Forms;
using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using WebSocketSharp.Net.WebSockets;
using static RBX_Alt_Manager.Program;

namespace RBX_Alt_Manager.Nexus
{
    public class ControlledAccount
    {
        [JsonIgnore] public Account LinkedAccount;
        [JsonIgnore] public AccountStatus Status;

        [JsonIgnore] public DateTime LastPing;

        public string Username;
        public string AutoExecute = "";

        public long PlaceId;
        public string JobId;
        [JsonIgnore] public string InGameJobId;
        public double RelaunchDelay = 30;

        public bool AutoRelaunch;
        public bool IsChecked;
        public bool ClientCanReceive;

        [JsonIgnore] public WebSocketContext Context;

        public ControlledAccount(Account account)
        {
            LinkedAccount = account;
            Username = LinkedAccount?.Username;
            Status = AccountStatus.Offline;
            LastPing = DateTime.Now.AddSeconds(-20);
        }

        public void Connect(WebSocketContext Context)
        {
            if (Status == AccountStatus.Online)
            {
                Logger.Warn($"{Username} was already connected, disconnecting...");
                Disconnect();
            }

            Status = AccountStatus.Online;
            LastPing = DateTime.Now;

            this.Context = Context;

            AccountControl ac = AccountControl.Instance;
            if (ac != null && Context != null)
            {
                lock (ac.ContextListLock)
                    ac.ContextList[Context] = this;

                RefreshAccountsView(ac);
            }

            Logger.Info($"{Username} has connected");

            if (!string.IsNullOrEmpty(AutoExecute))
            {
                WebSocketContext connectedContext = Context;
                Task.Run(async () =>
                {
                    while (!ClientCanReceive)
                    {
                        if (Status != AccountStatus.Online || this.Context != connectedContext || connectedContext?.WebSocket == null)
                            return;

                        WebSocketSharp.WebSocketState state = connectedContext.WebSocket.ReadyState;
                        if (state == WebSocketSharp.WebSocketState.Closing || state == WebSocketSharp.WebSocketState.Closed)
                            return;

                        await Task.Delay(80).ConfigureAwait(false);
                    }

                    if (Status == AccountStatus.Online && this.Context == connectedContext && connectedContext?.WebSocket?.ReadyState == WebSocketSharp.WebSocketState.Open)
                        SendMessage("execute " + AutoExecute);
                });
            }
        }

        public void Disconnect()
        {
            Logger.Info($"{Username} has disconnected");

            Status = AccountStatus.Offline;
            ClientCanReceive = false;

            WebSocketContext context = Context;
            Context = null;

            AccountControl ac = AccountControl.Instance;
            if (ac != null)
            {
                if (context != null)
                {
                    lock (ac.ContextListLock)
                        ac.ContextList.Remove(context);
                }

                RefreshAccountsView(ac);
            }
        }

        private void RefreshAccountsView(AccountControl ac)
        {
            if (ac == null || ac.IsDisposed || ac.Disposing || !ac.IsHandleCreated) return;

            var view = ac.AccountsView;
            if (view == null || view.IsDisposed || view.Disposing) return;

            try
            {
                ac.InvokeIfRequired(() =>
                {
                    if (!ac.IsDisposed && !ac.Disposing && !view.IsDisposed && !view.Disposing)
                        view.RefreshObject(this);
                });
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        private static void InvokeOnControl(Action<AccountControl> action)
        {
            AccountControl ac = AccountControl.Instance;
            if (ac == null || ac.IsDisposed || ac.Disposing || !ac.IsHandleCreated) return;

            try
            {
                ac.InvokeIfRequired(() =>
                {
                    if (!ac.IsDisposed && !ac.Disposing)
                        action(ac);
                });
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        private static bool TryGetPayloadValue(Command command, string key, out string value)
        {
            value = null;
            return command?.Payload != null && command.Payload.TryGetValue(key, out value) && value != null;
        }

        private static bool TryParseIntParts(string value, int expectedCount, out int[] result)
        {
            result = null;
            if (string.IsNullOrWhiteSpace(value)) return false;

            string[] parts = value.Split(',');
            if (parts.Length != expectedCount) return false;

            int[] parsed = new int[expectedCount];
            for (int i = 0; i < expectedCount; i++)
            {
                if (!int.TryParse(parts[i].Trim(), out parsed[i]))
                    return false;
            }

            result = parsed;
            return true;
        }

        public void HandleMessage(string Message)
        {
            if (string.IsNullOrEmpty(Message)) return;

            if (Message.TryParseJson(out Command command))
            {
                if (command == null || string.IsNullOrEmpty(command.Name)) return;

#if DEBUG
                if (command.Name != "ping")
                    Console.WriteLine($"{command.Name}: {Message}");
#endif

                if (command.Name == "ping")
                {
                    LastPing = DateTime.Now;
                    ClientCanReceive = true;
                }
                else if (command.Name == "Log")
                {
                    if (TryGetPayloadValue(command, "Content", out string logContent))
                        InvokeOnControl(ac => ac.LogMessage(logContent));
                }
                else if (command.Name == "GetText")
                {
                    if (TryGetPayloadValue(command, "Name", out string elementName) && !string.IsNullOrEmpty(elementName))
                    {
                        string text = string.Empty;
                        InvokeOnControl(ac => text = ac.GetTextFromElement(elementName));
                        SendMessage($"ElementText:{text}");
                    }
                }
                else if (command.Name == "SetRelaunch")
                {
                    if (TryGetPayloadValue(command, "Seconds", out string secondsStr) && double.TryParse(secondsStr, out double Delay))
                    {
                        Logger.Info($"Relaunch Delay for {Username} has been set to {Delay} through Nexus");
                        RelaunchDelay = Delay;
                    }
                }
                else if (command.Name == "SetAutoRelaunch")
                {
                    if (TryGetPayloadValue(command, "Content", out string relaunchStr) && !string.IsNullOrEmpty(relaunchStr) && bool.TryParse(relaunchStr, out bool bRelaunch))
                        AutoRelaunch = bRelaunch;
                }
                else if (command.Name == "SetPlaceId")
                {
                    if (TryGetPayloadValue(command, "Content", out string placeIdStr) && !string.IsNullOrEmpty(placeIdStr) && long.TryParse(placeIdStr, out long lPlaceId))
                        PlaceId = lPlaceId;
                }
                else if (command.Name == "SetJobId")
                {
                    if (TryGetPayloadValue(command, "Content", out string jobIdStr) && !string.IsNullOrEmpty(jobIdStr))
                        JobId = jobIdStr;
                }
                else if (command.Name == "Echo")
                {
                    if (TryGetPayloadValue(command, "Content", out string echoContent) && !string.IsNullOrEmpty(echoContent))
                        InvokeOnControl(ac => ac.EmitMessage(echoContent, true));
                }
                else if (Enum.TryParse(command.Name, out CommandCreateElement elementType))
                {
                    if (elementType == CommandCreateElement.NewLine)
                    {
                        InvokeOnControl(ac => ac.NewLine());
                        return;
                    }

                    if (!TryGetPayloadValue(command, "Name", out string elementName) || string.IsNullOrEmpty(elementName))
                        return;

                    if (!TryGetPayloadValue(command, "Content", out string elementContent))
                        return;

                    Size size = new Size(75, 22);
                    Padding margin = new Padding(3, 2, 3, 3);

                    if (TryGetPayloadValue(command, "Margin", out string margins) && TryParseIntParts(margins, 4, out int[] marginParts))
                        margin = new Padding(marginParts[0], marginParts[1], marginParts[2], marginParts[3]);

                    if (TryGetPayloadValue(command, "Size", out string sizeStr) && TryParseIntParts(sizeStr, 2, out int[] sizeParts))
                        size = new Size(sizeParts[0], sizeParts[1]);

                    switch (elementType)
                    {
                        case CommandCreateElement.CreateButton:
                            InvokeOnControl(ac => ac.AddCustomButton(elementName, elementContent, size, margin));
                            return;

                        case CommandCreateElement.CreateTextBox:
                            InvokeOnControl(ac => ac.AddCustomTextBox(elementName, elementContent, size, margin));
                            return;

                        case CommandCreateElement.CreateNumeric:
                            if (TryGetPayloadValue(command, "DecimalPlaces", out string decimalsStr) &&
                                TryGetPayloadValue(command, "Increment", out string incrementStr) &&
                                decimal.TryParse(elementContent, out decimal DefaultValue) &&
                                int.TryParse(decimalsStr, out int Decimals) &&
                                decimal.TryParse(incrementStr, out decimal Increment))
                            {
                                InvokeOnControl(ac => ac.AddCustomNumericUpDown(elementName, DefaultValue, Decimals, Increment, size, margin));
                            }

                            return;

                        case CommandCreateElement.CreateLabel:
                            InvokeOnControl(ac => ac.AddCustomLabel(elementName, elementContent, margin));
                            return;
                    }
                }
            }
        }

        public void SendMessage(string Message)
        {
            if (Status == AccountStatus.Offline || Context?.WebSocket == null || Context.WebSocket.ReadyState != WebSocketSharp.WebSocketState.Open)
                return;

            try
            {
                Context.WebSocket.Send(Message);
            }
            catch (Exception ex)
            {
                Logger.Warn($"[ControlledAccount::SendMessage] Failed to send message to {Username}: {ex.Message}");
            }
        }
    }
}