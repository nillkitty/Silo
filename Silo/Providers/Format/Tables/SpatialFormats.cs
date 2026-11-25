using System.IO;
using DuckDB.NET.Data;
using Silo.Contracts.ConnectorServices;
using Silo.Providers.Data.Source;
using Silo.Providers.Reflection;
using Telefrag.DI;

namespace Silo.Providers.Format.Tables;

/// <summary>
///     Reading the files GDAL knows (through DuckDB's <c>spatial</c> extension): a table for each layer, the geometry as WKT.
/// </summary>
public static class SpatialTables
{
    public static void Prepare(DuckDBConnection conn) => DuckDb.Load(conn, "spatial");

    /// <summary>The layers of the file, a table each.</summary>
    public static IReadOnlyList<ITabularDataSource> Open(string path, IDataProvider? owner)
    {
        List<string> layers;
        using (var conn = DuckDb.Open())
        {
            Prepare(conn);
            layers = DuckDb.Column(conn, $"SELECT struct_extract(l, 'name') FROM (SELECT unnest(layers) AS l FROM ST_Read_Meta({DuckDb.Literal(path)}))");
        }

        if (layers.Count == 0) layers.Add(Path.GetFileNameWithoutExtension(path));
        return layers.Select(layer => (ITabularDataSource)new DuckDbTable(owner, layer, path,
                                                                           new TableQuery($"ST_Read({DuckDb.Literal(path)}, layer = {DuckDb.Literal(layer)})", Prepare)))
                     .ToList();
    }
}

/// <summary>A GDAL-read file format that is its own file format (not a dialect of another).</summary>
public abstract class SpatialFileFormat(string displayName, string fileExtension, string contentType) : TableFileFormat(displayName, fileExtension, contentType)
{
    public override IReadOnlyList<ITabularDataSource> OpenTables(string path, IDataProvider? owner = null) => SpatialTables.Open(path, owner);
}

/// <summary>A GDAL-read format written in XML: a dialect of XML (so it opens as a tree too) whose layers are tables.</summary>
public abstract class SpatialXmlFormat(string displayName, string fileExtension, string contentType)
    : DialectFileFormat<XmlFormat>(displayName, fileExtension, contentType), ITableFile, Diagramming.IBindableFormat
{
    public object? Bind(Uri uri) => TableBinding.Bind(this, uri);

    public IReadOnlyList<ITabularDataSource> OpenTables(string path, IDataProvider? owner = null) => SpatialTables.Open(path, owner);

    public IEnumerable<ITabularDataSource> Read(FileStream stream) => OpenTables(stream.Name, this);

    public IEnumerable<DataVerb> GetSupportedVerbs() => [];
}

/// <summary>An OGC GeoPackage (a SQLite database of features and tiles).</summary>
[Singleton(typeof(IFileFormat))]
public sealed class GeoPackageFormat() : SpatialFileFormat("GeoPackage", "gpkg", "application/geopackage+sqlite3");

/// <summary>An Esri shapefile (the <c>.shp</c>, with its <c>.dbf</c> and <c>.shx</c> beside it).</summary>
[Singleton(typeof(IFileFormat))]
public sealed class ShapefileFormat() : SpatialFileFormat("Esri Shapefile", "shp", "application/x-shapefile");

/// <summary>A dBASE table (on its own, or the attributes of a shapefile).</summary>
[Singleton(typeof(IFileFormat))]
public sealed class DbaseFormat() : SpatialFileFormat("dBASE Table", "dbf", "application/dbase");

/// <summary>A FlatGeobuf file.</summary>
[Singleton(typeof(IFileFormat))]
public sealed class FlatGeobufFormat() : SpatialFileFormat("FlatGeobuf File", "fgb", "application/flatgeobuf");

/// <summary>A KML file (Google Earth placemarks, paths and polygons).</summary>
[Singleton(typeof(IFileFormat))]
public sealed class KmlFormat() : SpatialXmlFormat("KML File", "kml", "application/vnd.google-earth.kml+xml");

/// <summary>A GPS Exchange file (waypoints, routes and tracks).</summary>
[Singleton(typeof(IFileFormat))]
public sealed class GpxFormat() : SpatialXmlFormat("GPS Exchange File", "gpx", "application/gpx+xml");

/// <summary>A Geography Markup Language file.</summary>
[Singleton(typeof(IFileFormat))]
public sealed class GmlFormat() : SpatialXmlFormat("GML File", "gml", "application/gml+xml");
