using System.Text;

namespace PropertySite.Api.Schools;

public static class Geo
{
    private const double EarthRadiusKm = 6371.0088;

    /// <summary>Great-circle (straight-line) distance in kilometres.</summary>
    public static double HaversineKm(double lat1, double lng1, double lat2, double lng2)
    {
        static double Rad(double d) => d * Math.PI / 180.0;
        var dLat = Rad(lat2 - lat1);
        var dLng = Rad(lng2 - lng1);
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                Math.Cos(Rad(lat1)) * Math.Cos(Rad(lat2)) * Math.Sin(dLng / 2) * Math.Sin(dLng / 2);
        return 2 * EarthRadiusKm * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }

    /// <summary>Even-odd point-in-polygon across all rings, so inner rings (holes) and multi-part polygons work. Points are (lng, lat).</summary>
    public static bool PointInRings(double lat, double lng, IReadOnlyList<(double Lng, double Lat)[]> rings)
    {
        var inside = false;
        foreach (var ring in rings)
        {
            for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
            {
                var (xi, yi) = ring[i];
                var (xj, yj) = ring[j];
                if ((yi > lat) != (yj > lat) && lng < (xj - xi) * (lat - yi) / (yj - yi) + xi)
                    inside = !inside;
            }
        }
        return inside;
    }

    public static byte[] PackRings(IReadOnlyList<(double Lng, double Lat)[]> rings)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(rings.Count);
        foreach (var r in rings)
        {
            w.Write(r.Length);
            foreach (var (x, y) in r) { w.Write(x); w.Write(y); }
        }
        return ms.ToArray();
    }

    public static List<(double Lng, double Lat)[]> UnpackRings(byte[] data)
    {
        using var r = new BinaryReader(new MemoryStream(data), Encoding.UTF8);
        var rings = new List<(double, double)[]>(r.ReadInt32());
        for (var n = rings.Capacity; n > 0; n--)
        {
            var pts = new (double, double)[r.ReadInt32()];
            for (var i = 0; i < pts.Length; i++) pts[i] = (r.ReadDouble(), r.ReadDouble());
            rings.Add(pts);
        }
        return rings;
    }
}

/// <summary>Minimal ESRI shapefile (.shp polygon) + dBASE (.dbf) reader so no GIS package is needed.</summary>
public static class ShapefileReader
{
    public record PolygonRecord(IReadOnlyDictionary<string, string> Attributes, List<(double Lng, double Lat)[]> Rings,
        double MinLng, double MinLat, double MaxLng, double MaxLat);

    public static IEnumerable<PolygonRecord> Read(string shpPath)
    {
        var dbfPath = Path.ChangeExtension(shpPath, ".dbf");
        var attrs = ReadDbf(dbfPath);
        using var fs = File.OpenRead(shpPath);
        using var r = new BinaryReader(fs);
        fs.Position = 100; // main header
        var index = 0;
        while (fs.Position + 8 <= fs.Length)
        {
            r.ReadBytes(4); // record number (big-endian)
            var lengthBytes = r.ReadBytes(4);
            var contentWords = (lengthBytes[0] << 24) | (lengthBytes[1] << 16) | (lengthBytes[2] << 8) | lengthBytes[3];
            var next = fs.Position + contentWords * 2L;
            var type = r.ReadInt32();
            if (type is 5 or 15 or 25)
            {
                var minX = r.ReadDouble(); var minY = r.ReadDouble(); var maxX = r.ReadDouble(); var maxY = r.ReadDouble();
                var numParts = r.ReadInt32(); var numPoints = r.ReadInt32();
                var parts = new int[numParts + 1];
                for (var i = 0; i < numParts; i++) parts[i] = r.ReadInt32();
                parts[numParts] = numPoints;
                var pts = new (double, double)[numPoints];
                for (var i = 0; i < numPoints; i++) pts[i] = (r.ReadDouble(), r.ReadDouble());
                var rings = new List<(double, double)[]>();
                for (var p = 0; p < numParts; p++) rings.Add(pts[parts[p]..parts[p + 1]]);
                yield return new PolygonRecord(index < attrs.Count ? attrs[index] : new Dictionary<string, string>(), rings, minX, minY, maxX, maxY);
            }
            index++;
            fs.Position = next;
        }
    }

    public static List<Dictionary<string, string>> ReadDbf(string path)
    {
        var rows = new List<Dictionary<string, string>>();
        using var fs = File.OpenRead(path);
        using var r = new BinaryReader(fs);
        var header = r.ReadBytes(32);
        var count = BitConverter.ToInt32(header, 4);
        var headerLen = BitConverter.ToUInt16(header, 8);
        var recLen = BitConverter.ToUInt16(header, 10);
        var fields = new List<(string Name, int Len)>();
        while (fs.Position < headerLen - 1)
        {
            var f = r.ReadBytes(32);
            if (f[0] == 0x0D) break;
            fields.Add((Encoding.ASCII.GetString(f, 0, 11).TrimEnd('\0', ' '), f[16]));
        }
        fs.Position = headerLen;
        for (var i = 0; i < count; i++)
        {
            var rec = r.ReadBytes(recLen);
            if (rec.Length < recLen) break;
            var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var off = 1; // deletion flag
            foreach (var (name, len) in fields)
            {
                row[name] = Encoding.UTF8.GetString(rec, off, len).Trim('\0', ' ');
                off += len;
            }
            rows.Add(row);
        }
        return rows;
    }
}
