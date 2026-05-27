import {
  DynamoDBClient,
  UpdateItemCommand,
  AttributeValue,
} from "@aws-sdk/client-dynamodb";

const client = new DynamoDBClient({});
const TABLE_NAME = process.env.TABLE_NAME || "AdventureWorks-Core";

interface DynamoDBImage {
  [key: string]: AttributeValue;
}

export const handler = async (event: any): Promise<void> => {
  console.log(`Received ${event.Records?.length || 0} records from DynamoDB Stream`);

  for (const record of event.Records || []) {
    try {
      // We only care about inserts and updates to BOM items
      if (record.eventName === "REMOVE") {
        continue;
      }

      const newImage: DynamoDBImage = record.dynamodb?.NewImage;
      if (!newImage) continue;

      // Only process BillOfMaterials items
      if (newImage.EntityType?.S !== "BillOfMaterials") {
        continue;
      }

      const pk = newImage.PK?.S;
      const sk = newImage.SK?.S;
      if (!pk || !sk) continue;

      const hasEndDate = !!newImage.EndDate?.S;
      const pathPrefix = newImage.PathPrefix?.S;
      const componentId = newImage.ComponentID?.N;

      if (hasEndDate) {
        // This BOM relationship is no longer active → remove from GSI6
        try {
          await client.send(
            new UpdateItemCommand({
              TableName: TABLE_NAME,
              Key: {
                PK: { S: pk },
                SK: { S: sk },
              },
              UpdateExpression: "REMOVE GSI6PK, GSI6SK",
              ConditionExpression:
                "attribute_exists(GSI6PK) OR attribute_exists(GSI6SK)",
            })
          );
          console.log(`Removed GSI6 keys from ${pk} | ${sk}`);
        } catch (err: any) {
          // Condition failed means keys weren't there — that's fine
          if (err.name !== "ConditionalCheckFailedException") {
            console.error(`Error removing GSI6 from ${pk}|${sk}:`, err);
          }
        }
      } else {
        // Active BOM — ensure GSI6 keys are present
        if (pathPrefix && componentId) {
          try {
            await client.send(
              new UpdateItemCommand({
                TableName: TABLE_NAME,
                Key: {
                  PK: { S: pk },
                  SK: { S: sk },
                },
                UpdateExpression: "SET GSI6PK = :pk, GSI6SK = :sk",
                ExpressionAttributeValues: {
                  ":pk": { S: `PATH_PREFIX#${pathPrefix}` },
                  ":sk": { S: `BOM#${componentId}` },
                },
                ConditionExpression: "attribute_not_exists(GSI6PK)",
              })
            );
            console.log(`Ensured GSI6 keys on ${pk} | ${sk}`);
          } catch (err: any) {
            if (err.name !== "ConditionalCheckFailedException") {
              console.error(`Error ensuring GSI6 on ${pk}|${sk}:`, err);
            }
          }
        }
      }
    } catch (error) {
      console.error("Failed to process record:", error);
      // Continue processing other records
    }
  }
};
```

Now create a minimal package.json for the Lambda so it can be bundled.