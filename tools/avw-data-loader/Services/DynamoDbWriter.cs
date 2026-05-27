using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace AvwDataLoader.Services;

/// <summary>
/// Handles writing items to DynamoDB following the v1 design patterns.
/// 
/// Supports:
/// - Efficient batch writes (up to 25 items per request)
/// - TransactWriteItems for strong consistency (e.g. Order + GSI1 summary)
/// 
/// References:
/// - docs/14-dotnet-examples.md (S8 TransactWriteItems pattern)
/// - docs/12-single-table-design-v1.md (Locked write strategy)
/// </summary>
public class DynamoDbWriter
{
    private readonly AmazonDynamoDBClient _client;
    private readonly string _coreTableName;
    private readonly string _partyTableName;

    public DynamoDbWriter(
        string region,
        string coreTableName,
        string partyTableName)
    {
        _client = new AmazonDynamoDBClient(Amazon.RegionEndpoint.GetBySystemName(region));
        _coreTableName = coreTableName;
        _partyTableName = partyTableName;
    }

    /// <summary>
    /// Exposes the underlying DynamoDB client for advanced operations (e.g. backfills, targeted updates).
    /// </summary>
    public AmazonDynamoDBClient Client => _client;

    public string CoreTableName => _coreTableName;
    public string PartyTableName => _partyTableName;

    /// <summary>
    /// Writes a batch of items to the specified table.
    /// Automatically handles the 25-item limit.
    /// </summary>
    public async Task WriteBatchAsync(IEnumerable<Dictionary<string, AttributeValue>> items, string tableName)
    {
        var itemList = items.ToList();
        if (itemList.Count == 0) return;

        const int batchSize = 25;

        for (int i = 0; i < itemList.Count; i += batchSize)
        {
            var batch = itemList.Skip(i).Take(batchSize).ToList();

            var writeRequests = batch.Select(item => new WriteRequest
            {
                PutRequest = new PutRequest { Item = item }
            }).ToList();

            var batchWriteRequest = new BatchWriteItemRequest
            {
                RequestItems = new Dictionary<string, List<WriteRequest>>
                {
                    [tableName] = writeRequests
                }
            };

            var response = await _client.BatchWriteItemAsync(batchWriteRequest);

            // Handle unprocessed items (rare but possible under high load)
            while (response.UnprocessedItems != null && response.UnprocessedItems.Count > 0)
            {
                Console.WriteLine($"[DynamoDbWriter] Retrying {response.UnprocessedItems[tableName].Count} unprocessed items...");
                await Task.Delay(200); // Simple backoff

                response = await _client.BatchWriteItemAsync(new BatchWriteItemRequest
                {
                    RequestItems = response.UnprocessedItems
                });
            }
        }
    }

    /// <summary>
    /// Writes an item using TransactWriteItems for strong consistency.
    /// Use this for high-value writes like creating an order (header + lines + GSI summary).
    /// </summary>
    public async Task WriteTransactAsync(List<TransactWriteItem> transactItems)
    {
        if (transactItems == null || transactItems.Count == 0)
            return;

        var request = new TransactWriteItemsRequest
        {
            TransactItems = transactItems,
            ReturnConsumedCapacity = ReturnConsumedCapacity.TOTAL
        };

        await _client.TransactWriteItemsAsync(request);
    }

    /// <summary>
    /// Helper to build a simple Put TransactWriteItem.
    /// </summary>
    public static TransactWriteItem BuildPutItem(string tableName, Dictionary<string, AttributeValue> item)
    {
        return new TransactWriteItem
        {
            Put = new Put
            {
                TableName = tableName,
                Item = item
            }
        };
    }

    // Convenience methods for the two tables
    public Task WriteBatchToCoreAsync(IEnumerable<Dictionary<string, AttributeValue>> items)
        => WriteBatchAsync(items, _coreTableName);

    public Task WriteBatchToPartyAsync(IEnumerable<Dictionary<string, AttributeValue>> items)
        => WriteBatchAsync(items, _partyTableName);
}
