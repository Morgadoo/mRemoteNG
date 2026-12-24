namespace mRemoteNG.Core.Config
{
    public enum ConfirmCloseEnum
    {
        Never,
        Exit,
        All,

        /// <summary>When exiting, and when closing several connections at once (legacy "Multiple").</summary>
        Multiple
    }
}
