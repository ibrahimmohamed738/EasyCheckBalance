//  ---------------------------------------------------------------------------------
//  Copyright © eDahab. All rights reserved.
//  ---------------------------------------------------------------------------------

namespace easyCheckBalance.Models
{
    /// <summary>One SMPP bind (row of dbo.SmppAccounts).</summary>
    public class SmppAccount
    {
        public string Name { get; set; }
        public string IPAddress { get; set; }
        public int Port { get; set; }
        public string Username { get; set; }
        public string Password { get; set; }

        public override string ToString() => $"{Name} ({IPAddress}:{Port})";
    }
}
