namespace ByteHop.Core.Sessions;

/// <summary>Chosen by the device that connects; shown above the code on the requested device.</summary>
public enum ViewMode
{
    /// <summary>"Nur ich sehe die Freigaben": only the connecting device sees the other's shares.</summary>
    OnlyMe,

    /// <summary>"Wir sehen uns gegenseitig": both devices see each other's shares.</summary>
    Mutual,
}
