namespace TabForge.Services.Import;

// Owns: the trained page-denoise network's weights as embedded text (written by the PDF round-trip harness, work\pdf-eval "train-denoise";
//   see DenoiseNet).
// Does not own: reading them (DenoiseNet).
// Tests: none of its own.
/// <summary>The embedded weights of <see cref="DenoiseNet"/>: an empty text means no trained network (the rule cleanup runs).</summary>
internal static class DenoiseNetWeights
{
    public static string Text() => string.Concat(
        "VEZURB+jUzwenec8reC0PMh85jn8+APvDgb++Bn6+BLs9Ajz4wgbBO8J+ucbRC4VDSLxFjgPEO766/cC5uPxGPfrEe/sCAINCv4kB/jn+OrP9OwE0vwNxPADHw5NSgL6IgEERCj2/Qj05f348fgAEP/x7Q8O/xAO",
        "JyogFxsPCBEA+vIG9+T/DfLk6PTnBzAD6/jy5AsW/uf6DfYGA/EG/QbyAwv5AgYT4fgH+f0HFfzuEur3FhjnDi7s9g3q2TVn+wIA+uH3JuL68Sr2AgnfERkL4wMM6g4MAwgH//QAEPf97+ju5OcN8xJLLwsaDeIh",
        "a0T+Genc+/z83OXz6ero7OjzFwsNBgURDwT6+goF/QEE//0MCvXwDfzs8AwCDBL50Lf/FB0OBPD9EhMc/frvBAT49QL+8wP67Oj5/wn7BfoAAAwS/A4RDv8E+tf+COzm+Nmn2uzXBf396f0H8gIMCgAMBwX5/wn3",
        "A/z9FAwpGBsiGQ4OFgT9+gHr5vbt5uXn8usOIhPu9/bk/w/z6vwW9wL79wkE/v4A//sF/gTt8wn27/gF/Pwb+fwJBP8WPhcJ+vUcOlY6EQAAARY/IP78DfoAEfz0E/js9RLx9PcKAPv8Efv6FQ0Q9QEE+iUn8fHz",
        "EgwWGQHi9AQPD/v29RHqBQ8DBA0VB/79+fUA7OUE/AYDCgTw7A/9+Pj6CAro1/jx6QL1CPbrJv0PAfP/DBP+7hAV6QPtCwT8B/H49BYD+gYM/xL/AQIV9gPv/QQS7vIfERjf9fD/JkQs9uzj4hoOCuXsBQcLDP8M",
        "Dg35DAAJBv8C/Av6CvoBDAju9Af7Cfr+6wYI7v0U4vIxIf4KA+/H9gb6Ef373vPz8/MBBvwQBPkK+QIFBfH79Q8DBfj+EBT4+O4XA+3yDgb+KAoBCAkDydW+AAj/HwkCDSUK9Qr/DBP87ikK+f/5BAUmBfjs9PYF",
        "HvwEEfry7P78Gy0I8PEH8QIUDwYHCvjt/QAEBg8I7PL5BAr/AvX+/v0D/PD5+fX0AAH/GTAN9/4JCEtgRwbxAu0PNhL8//j08PL0+/wE+QEH+vkI+vgIAgL9/Pz8DwAD/foVGgna9wsEKDf9gd8QGhMiB9P6Bwn4",
        "Ag8FCAH09vj9AwL+/wEUCg/1+g8LAPH19fwC5fnnAwDW6xXr9k4Y6Q4dCg44GhQv6fXe89Le7g/79xjm/wcN+fL9+voJ9+rr6ujj9RwOJkgzEBz+9AoqEvD2+ejuA/Pm8/js7f8H9vgKBQELDf8OCPv9//cHBgf2",
        "AgP0Bwf4AhMG+u4OBAoW/On5F+rn3Mi+5vAWDxoRByAgAP8IDv4PBQ38DAv9Eg/+6fn63PD66OEGBNbf8ADoIjH27wIdBy81Bw0k+eLr69nt/A36BA3/CQbrAgv1/AIG6QYiDxIA+vIRLfcLDekMQAmt4AoD+CQe",
        "3fsV9ekFIAUNA/voCA39+QUGDgj79gsIEOr07PX15O8ECvYKBAAFBQwPJB4ADQoTFRogCQ/16dfU5NvlBQzs5fj8FBr+9hARAQ7jzc/+6tvrABIZLST8ChMiGSIN+BQI//od/fgY/+LQ6fnq7gUN4gQN9w32/NkM",
        "+RcC2YH4+fLq7ubH8xDnCvPrERkODugPEPHyFn8N+g/yE/Yc7A7q8u0O7hCB");
}
